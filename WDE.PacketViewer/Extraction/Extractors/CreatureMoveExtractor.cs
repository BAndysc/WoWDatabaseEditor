using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.QueryGenerators.Base;
using WDE.SqlQueryGenerator;

namespace WDE.PacketViewer.Extraction.Extractors;

/// <summary>Creatures which don't fall, or which never leave their place, and the database doesn't know it: there they stand on the ground, walk along it, or run after their enemy.</summary>
[AutoRegister]
[SingleInstance]
public class CreatureMoveExtractor(ICachedDatabaseProvider database, IEnumerable<ICreatureMoveProvider> providers) : ISniffCandidateExtractor
{
    public const string CandidateKind = "movement";

    /// <summary>So many creatures are enough to be sure.</summary>
    private const int Many = 3;

    private readonly ICreatureMoveProvider? moves = providers.FirstOrDefault();

    public string Kind => CandidateKind;
    public string Description => "Creatures which fly or never leave their place in the sniff, and do not in the database";

    public async Task Extract(SniffExtractionContext context, List<SniffCandidate> result, CancellationToken token)
    {
        if (moves == null)
            return;
        // (who sits on something is held by it)
        var ofEntries = context.Creatures.Where(c => c.First is { MoveState: not null, IsPassenger: false, WasDeadAtFirst: false }).GroupBy(c => c.Entry).ToList();
        foreach (var known in await moves.GetStates([.. ofEntries.Select(g => g.Key)]))
        {
            token.ThrowIfCancellationRequested();
            List<SniffedObject> units = [.. ofEntries.Find(g => g.Key == known.Entry)!];
            var seen = StateOf(known.Entry, units);
            var missing = new CreatureMoveState(known.Entry, seen.Flies && !known.Flies, seen.IsRooted && !known.IsRooted);
            if (missing is { Flies: false, IsRooted: false })
                continue;
            result.Add(CandidateOf(missing, units, context.AgeOf(units[0]).IsNewer));
        }
    }

    /// <summary>What nearly all of them do.</summary>
    internal static CreatureMoveState StateOf(uint entry, IReadOnlyList<SniffedObject> units) => new(entry,
        CreatureTemplateExtractor.Usual(units.Select(u => u.First.MoveState!.Value.Flies)) == true,
        CreatureTemplateExtractor.Usual(units.Select(u => u.First.MoveState!.Value.IsRooted)) == true && units.All(u => u.Moves == 0));

    private SniffCandidate CandidateOf(CreatureMoveState missing, List<SniffedObject> units, bool isNewer)
    {
        var name = database.GetCachedCreatureTemplate(missing.Entry)?.Name ?? "";
        List<string> notes = [];
        if (units.Count < Many)
            notes.Add("Few were seen: a script or a spell can have done it");
        else if (units.TrueForAll(u => u.First.Spawned && u.First.IsSummon))
            notes.Add("All of them were summoned: their script can have done it");
        if (isNewer)
            notes.Add("The sniff is of a newer client: later the creature can have got another way to move");
        return new SniffCandidate
        {
            Id = $"{Kind}:{missing.Entry}", Kind = Kind, Entry = missing.Entry, Notes = notes, IsOnlyOfLooks = units.TrueForAll(u => u.Moves == 0),
            SniffGuids = [.. units.Select(u => u.GuidString).Take(SniffCandidate.MaxGuids)],
            Packets = [.. units.Select(u => u.First.FirstPacket).Order().Take(SniffCandidate.MaxPackets)],
            Confidence = units.Count >= Many ? ExtractionConfidence.High : ExtractionConfidence.Medium,
            Title = $"{name} ({missing.Entry}): {Describe(missing, units.TrueForAll(u => u.Moves == 0))}",
            Details = new { seen = units.Count, flies = missing.Flies, neverMoves = missing.IsRooted },
            CreateQuery = _ => Task.FromResult<IQuery?>(moves!.Add(missing, name))
        };
    }

    private static string Describe(CreatureMoveState state, bool standsStill) => state switch
    {
        { Flies: true, IsRooted: true } => "floats and never leaves its place",
        { Flies: true } => standsStill ? "floats (no gravity)" : "flies",
        _ => "never leaves its place"
    };
}
