using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Utils;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Extraction.Pools;
using WDE.QueryGenerators.Base;
using WDE.SqlQueryGenerator;

namespace WDE.PacketViewer.Extraction.Extractors;

/// <summary>Spots on which the database has two creatures, but only one was there each time.</summary>
[AutoRegister]
[SingleInstance]
public class DoubledSpawnExtractor(ICachedDatabaseProvider database, SpawnPoolWriter poolWriter, IEnumerable<ISharedSpawnProvider> providers) : ISniffCandidateExtractor
{
    /// <summary>By chance two entries are not so many times on one spot.</summary>
    private const int SurelyAlike = 3;
    /// <summary>More spots of an entry are one suggestion: each sight of a creature became a spawn.</summary>
    private const int ManySpots = 3;
    /// <summary>Only for a query which is shown, after the ones of new spawns.</summary>
    private const uint PreviewPool = 16500000;

    private readonly ISharedSpawnProvider? provider = providers.FirstOrDefault();

    public const string KindName = "double";
    public string Kind => KindName;
    public string Description => "Spots on which the database has two creatures, but only one was there each time: added twice, or one of several looks";

    public async Task Extract(SniffExtractionContext context, List<SniffCandidate> result, CancellationToken token)
    {
        var spawns = new List<ICreature>();
        foreach (var map in context.Creatures.Where(c => c.DatabaseCreature != null).Select(c => c.Map).Distinct())
            spawns.AddRange(await database.GetCreaturesByMapAsync(map));
        token.ThrowIfCancellationRequested();
        var pools = await SpawnPools.Load(database, false);
        var ofEvents = (await database.GetGameEventCreaturesAsync()).Select(e => e.Guid).ToHashSet();
        var spots = DoubledSpots.Find(context.Creatures, spawns, entry => database.GetCachedCreatureTemplate(entry)?.Name, guid => pools.Of(guid) != null || ofEvents.Contains(guid)).ToList();

        var alike = spots.CountBy(EntriesOf).ToDictionary();
        uint preview = 0;
        foreach (var ofEntry in spots.Where(s => s.IsSameEntry).GroupBy(s => s.Spawns[0].Entry))
            if (ofEntry.ToList() is { Count: > ManySpots } many)
                result.Add(AddedAgainAndAgain(many));
            else
                result.AddRange(ofEntry.Select(AddedTwice));
        foreach (var spot in spots.Where(s => !s.IsSameEntry))
            result.Add(OneOfSeveral(spot, alike[EntriesOf(spot)], PreviewPool + preview++));
    }

    private static string EntriesOf(DoubledSpot spot) => string.Join(", ", spot.Spawns.Select(s => s.Entry).Distinct().Order());

    private static string GuidsOf(DoubledSpot spot) => string.Join(", ", spot.Spawns.Select(s => s.Guid));

    private string NameOf(DoubledSpot spot) => database.GetCachedCreatureTemplate(spot.Spawns[0].Entry)?.Name ?? $"{spot.Spawns[0].Entry}";

    private static string SeenNote(DoubledSpot spot) => $"Only one creature was there at a time ({spot.Seen.Count} seen), and nothing in the database chooses between the spawns: the server shows all of them, one inside the other";

    private SniffCandidate AddedTwice(DoubledSpot spot) => Candidate(spot, ExtractionConfidence.Medium,
        $"{NameOf(spot)} ({spot.Spawns[0].Entry}): the spawns {GuidsOf(spot)} are on one spot",
        "It is the same creature, added more than once: delete the spawn which has no path, addon or script of its own. No SQL is written, as other tables can refer to each of them", null);

    private SniffCandidate AddedAgainAndAgain(List<DoubledSpot> spots)
    {
        var spawns = spots.Sum(s => s.Spawns.Count);
        var (name, entry) = (NameOf(spots[0]), spots[0].Spawns[0].Entry);
        return new SniffCandidate
        {
            Id = $"double:entry:{entry}", Kind = Kind, Entry = entry, Confidence = ExtractionConfidence.High,
            Title = $"{name} ({entry}): {spawns} spawns are on only {spots.Count} spots",
            SniffGuids = [.. spots.SelectMany(s => s.Seen).Take(SniffCandidate.MaxGuids).Select(u => u.GuidString)], Packets = [.. spots.SelectMany(s => s.Seen).Take(SniffCandidate.MaxPackets).Select(u => u.First.FirstPacket)],
            Notes =
            [
                "On each spot only one creature was there at a time, one after the other, and nothing in the database chooses between the spawns: the server shows all of them, one inside the other",
                (spawns > spots.Count * 2 ? "It looks as if each creature which came there was added as a spawn of its own. Keep one spawn on each spot, or none when a script or an event makes them (a wave of attackers)"
                    : "It is the same creature, added more than once: on each spot delete the spawn which has no path, addon or script of its own") + ". No SQL is written, as other tables can refer to each of them",
                $"The spawns: {string.Join("; ", spots.Take(MaxShown).Select(GuidsOf))}{(spots.Count > MaxShown ? $" and {spots.Count - MaxShown} more spots" : "")}"
            ]
        };
    }

    private const int MaxShown = 30;

    private SniffCandidate OneOfSeveral(DoubledSpot spot, int alike, uint previewPool)
    {
        var entries = spot.Spawns.Select(s => s.Entry).Distinct().ToList();
        var hasTable = provider?.CanShare(false, entries.Count) == true;
        var others = string.Join(", ", spot.Spawns.Skip(1).Select(s => s.Guid));
        return Candidate(spot, alike >= SurelyAlike ? ExtractionConfidence.High : ExtractionConfidence.Medium,
            $"{NameOf(spot)} ({EntriesOf(spot)}): the spawns {GuidsOf(spot)} take turns on one spot",
            (alike > 1 ? $"The same entries share {alike} spots. " : "") + "Each time the server chooses one of them: " +
            (hasTable ? $"the spawn {spot.Spawns[0].Guid} gets all of the entries, then delete {others}" : "a pool does it"),
            preview => hasTable ? Task.FromResult<IQuery?>(provider!.Share(false, spot.Spawns[0].Guid, entries, NameOf(spot))) : WritePool(spot, preview ? previewPool : null));
    }

    private async Task<IQuery?> WritePool(DoubledSpot spot, uint? previewPool)
    {
        var (last, name) = (spot.Spawns[^1], NameOf(spot));
        var plan = SpawnPoolPlan.ForSpotOf(spot.Spawns.SkipLast(1).Select(s => new PlacedSpawn(s.Guid, s.Map, new Vector3(s.X, s.Y, s.Z))), name);
        var query = Queries.BeginTransaction(DataDatabaseType.World);
        await poolWriter.Write(query, plan, new NewPoolMember(last.Guid, false, name), previewPool);
        return query.Close();
    }

    private SniffCandidate Candidate(DoubledSpot spot, ExtractionConfidence confidence, string title, string note, System.Func<bool, Task<IQuery?>>? write) => new()
    {
        Id = $"double:{spot.Spawns[0].Guid}", Kind = Kind, Entry = spot.Spawns[0].Entry, DatabaseGuid = spot.Spawns[0].Guid, Confidence = confidence, Title = title,
        SniffGuids = [.. spot.Seen.Take(SniffCandidate.MaxGuids).Select(u => u.GuidString)], Packets = [.. spot.Seen.Take(SniffCandidate.MaxPackets).Select(u => u.First.FirstPacket)],
        Notes = [note, SeenNote(spot)],
        CreateQuery = write == null ? null : isExecuted => write(!isExecuted)
    };
}
