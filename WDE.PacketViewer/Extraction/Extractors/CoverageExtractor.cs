using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Extractors;

/// <summary>Creatures which do something in the sniff and have no script.</summary>
[AutoRegister]
[SingleInstance]
public class CoverageExtractor : ISniffCandidateExtractor
{
    private static readonly SniffEventType[] Interesting =
    [
        SniffEventType.Chat, SniffEventType.SpellCast, SniffEventType.Emote, SniffEventType.AnimKitOneshot,
        SniffEventType.AnimKitSet, SniffEventType.ObjectSound, SniffEventType.Jump, SniffEventType.VehicleEnter
    ];

    private const int ShownPackets = 5;

    private readonly ICachedDatabaseProvider database;

    public CoverageExtractor(ICachedDatabaseProvider database)
    {
        this.database = database;
    }

    public string Kind => "coverage";
    public string Description => "Creatures which talk, cast or play emotes in the sniff and have no script in the database (a to-do list, no SQL)";

    private sealed record UnknownObject(uint Entry, string? Name);
    private sealed record UnknownObjects(IReadOnlyList<UnknownObject> Creatures, IReadOnlyList<UnknownObject> GameObjects);

    private static List<UnknownObject> UnknownOf(SniffExtractionContext context, bool gameObjects) => context.UnknownEntries.Where(e => e.isGameObject == gameObjects).Select(e => e.entry).Order()
        .Select(entry => new UnknownObject(entry, context.Sniffs.Select(s => (gameObjects ? s.GameObjectNames : s.CreatureNames).GetValueOrDefault(entry)).FirstOrDefault(n => n != null))).ToList();

    public Task Extract(SniffExtractionContext context, List<SniffCandidate> result, CancellationToken token)
    {
        var firstPackets = new Dictionary<string, List<int>>();
        foreach (var e in context.Sniffs.SelectMany(s => s.Events))
        {
            if (e.Guid == null || !e.IsOfCreature || !Interesting.Contains(e.Type))
                continue;
            if (!firstPackets.TryGetValue(e.Guid, out var packets))
                packets = firstPackets[e.Guid] = new List<int>();
            if (packets.Count < ShownPackets)
                packets.Add(e.Packet);
        }

        foreach (var group in context.Creatures.GroupBy(c => c.Entry))
        {
            if (database.GetCachedCreatureTemplate(group.Key) is not { } template || context.ScriptsOf(template) != null)
                continue;
            var counts = new SniffEventCounts();
            foreach (var (type, count) in group.SelectMany(c => c.Sightings).SelectMany(s => s.info.EventCounts))
                if (Interesting.Contains(type))
                    counts.Increase(type, count);
            if (counts.Count == 0)
                continue;
            var guids = group.Select(c => c.GuidString).ToHashSet();
            var summon = context.PlayerSummons.NoteOf(group.Key, out var ofClass);
            result.Add(new SniffCandidate
            {
                Id = $"coverage:{group.Key}", Kind = Kind, Entry = group.Key, SniffGuids = guids.Take(SniffCandidate.MaxGuids).ToList(), Details = counts,
                Packets = guids.SelectMany(g => firstPackets.GetValueOrDefault(g) ?? new List<int>()).Order().Take(ShownPackets).ToList(),
                Notes = summon == null ? new List<string>() : new List<string> { summon },
                Confidence = ofClass ? ExtractionConfidence.Low : counts.ContainsKey(SniffEventType.Chat) ? ExtractionConfidence.High : ExtractionConfidence.Medium,
                Title = $"{template.Name} ({group.Key}) has no script: {string.Join(", ", counts.OrderByDescending(c => c.Value).Select(c => $"{c.Value}x {c.Key.ToName()}"))}"
            });
        }
        if (context.UnknownEntries.Count > 0)
            result.Add(new SniffCandidate
            {
                Id = "coverage:templates", Kind = Kind, Confidence = ExtractionConfidence.High,
                Title = $"{context.UnknownEntries.Count} sniffed entries have no template in the database, they are left out",
                Notes = new List<string> { "Another expansion than the database, or missing templates" },
                Details = new UnknownObjects(UnknownOf(context, false), UnknownOf(context, true))
            });
        return Task.CompletedTask;
    }
}
