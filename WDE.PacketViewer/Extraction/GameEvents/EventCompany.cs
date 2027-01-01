using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction.Movement;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Extraction.GameEvents;

/// <summary>Something in the sniff, and the events in which it is there.</summary>
/// <param name="IsGameObject">else it is a creature</param>
/// <param name="Entry">of the template</param>
/// <param name="Map">on which it stands</param>
/// <param name="Position">there</param>
/// <param name="Events">empty = nothing tells that it is of one</param>
public readonly record struct EventPlace(bool IsGameObject, uint Entry, int Map, Vector3 Position, IReadOnlyList<short> Events)
{
    private const float AmongYards = 20;

    /// <summary>The two stand close together.</summary>
    public bool IsAmong(EventPlace other) => other.Map == Map && Vector3.Distance(other.Position, Position) <= AmongYards;
}

/// <summary>Things which stand among the decorations of a holiday nearly everywhere: they come with them, though the database doesn't know it.</summary>
public sealed class EventCompany
{
    /// <summary>One alone can be there by chance.</summary>
    private const int MinAround = 2;
    /// <summary>Of all places together.</summary>
    private const int MinEvidence = 5;

    private readonly List<EventPlace> ofEvents;
    private readonly ILookup<(bool, uint), EventPlace> others;

    public EventCompany(IEnumerable<EventPlace> places)
    {
        var all = places.ToList();
        ofEvents = all.FindAll(p => p.Events.Count > 0);
        others = all.Where(p => p.Events.Count == 0).ToLookup(p => (p.IsGameObject, p.Entry));
    }

    /// <param name="context">of all sniffs</param>
    /// <param name="database">for the spawns of what stands around, when the suggestions of a single entry are wanted</param>
    /// <param name="places">without a spawn</param>
    /// <param name="events">of the spawns in the database</param>
    /// <param name="token">of the search</param>
    public static async Task<EventCompany> Find(SniffExtractionContext context, IDatabaseProvider database, IReadOnlyCollection<SeenPlace> places, SpawnEvents events, CancellationToken token)
    {
        var usual = new Dictionary<(bool IsGameObject, uint Entry), IReadOnlyList<short>>();
        var all = new List<EventPlace>();
        foreach (var place in places)
        {
            var item = place.Units[0];
            var key = (item.IsGameObject, item.Entry);
            if (!usual.TryGetValue(key, out var known))
                known = usual[key] = events.UsualOf(item.IsGameObject, context.SpawnsOf(item).Select(s => s.Guid));
            all.Add(new EventPlace(item.IsGameObject, item.Entry, item.Map, place.Position, known));
        }
        if (context.OnlyEntry == null)
            all.AddRange(context.Creatures.Concat(context.GameObjects).Where(o => o is { DatabaseGuid: not null, Position: not null })
                .Select(o => new EventPlace(o.IsGameObject, o.Entry, o.Map, o.Position!.Value, events.UsualOf(o.IsGameObject, [o.DatabaseGuid!.Value]))));
        else if (all.Exists(p => p.Events.Count == 0))
            all.AddRange(await FindAround(context, database, all, events, token));
        return new EventCompany(all);
    }

    /// <summary>The context has only the wanted entry: the others are taken from the sniffs.</summary>
    private static async Task<List<EventPlace>> FindAround(SniffExtractionContext context, IDatabaseProvider database, List<EventPlace> places, SpawnEvents events, CancellationToken token)
    {
        var around = new List<EventPlace>();
        foreach (var (guid, info) in context.Sniffs.SelectMany(s => s.Objects).DistinctBy(o => o.Key))
            if (guid.Entry != context.OnlyEntry && !info.Spawned && info.HomePosition is { } home && guid.Type is UniversalHighGuid.Creature or UniversalHighGuid.Vehicle or UniversalHighGuid.GameObject)
            {
                var other = new EventPlace(guid.Type == UniversalHighGuid.GameObject, guid.Entry, MissingMaps.MapOf(guid, info), new Vector3(home[0], home[1], home[2]), []);
                if (places.Exists(p => p.IsAmong(other)))
                    around.Add(other);
            }
        var objects = await GameObjectSpawns.Load(database, [.. around.Where(a => a.IsGameObject).Select(a => a.Entry).Distinct()], token);
        var usual = new Dictionary<(bool IsGameObject, uint Entry), IReadOnlyList<short>>();
        foreach (var entry in around.Select(a => (a.IsGameObject, a.Entry)).Distinct())
        {
            token.ThrowIfCancellationRequested();
            usual[entry] = events.UsualOf(entry.IsGameObject, entry.IsGameObject ? objects.Of(entry.Entry).Select(o => o.Guid) : (await database.GetCreaturesByEntryAsync(entry.Entry)).Select(c => c.Guid));
        }
        return around.ConvertAll(a => a with { Events = usual[(a.IsGameObject, a.Entry)] }).FindAll(a => a.Events.Count > 0);
    }

    /// <param name="isGameObject">else it is a creature</param>
    /// <param name="entry">of the template</param>
    /// <param name="knownSpawns">how many the database has of it which are there all year</param>
    /// <returns>null = it has nothing to do with an event</returns>
    public short? Of(bool isGameObject, uint entry, int knownSpawns)
    {
        if (ofEvents.Count == 0)
            return null;
        var (all, among, evidence) = (0, new Dictionary<short, int>(), new Dictionary<short, int>());
        foreach (var place in others[(isGameObject, entry)])
        {
            ++all;
            foreach (var around in ofEvents.Where(place.IsAmong).SelectMany(e => e.Events).Where(id => id > 0).CountBy(id => id))
            {
                evidence[around.Key] = evidence.GetValueOrDefault(around.Key) + around.Value;
                if (around.Value >= MinAround)
                    among[around.Key] = among.GetValueOrDefault(around.Key) + 1;
            }
        }
        var most = among.OrderByDescending(a => a.Value).ThenBy(a => a.Key).FirstOrDefault();
        return most.Value * 2 > all + knownSpawns && evidence[most.Key] >= MinEvidence ? most.Key : null;
    }
}
