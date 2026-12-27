using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>Creatures of one entry which say one line each, at the same time after they come: it is one event with a random line, not a talk of them.</summary>
/// <param name="Actors">the others which do the same as the main actor</param>
/// <param name="Lines">what they say instead of the line of the main actor</param>
public sealed record SpawnLines(IReadOnlySet<string> Actors, IReadOnlyList<SniffEvent> Lines)
{
    /// <summary>The pause between the spawn and the line can differ that much.</summary>
    private const int SamePauseMs = 1500;

    private sealed class Creature
    {
        public required long SpawnMs { get; init; }
        public SniffEvent? Line { get; set; }
        public long Pause { get; set; }
        public int Count { get; set; }
    }

    /// <returns>null = the main actor does something else, or nobody does the same</returns>
    public static SpawnLines? Find(IReadOnlyList<SniffEvent> events, string mainActor, uint entry)
    {
        var creatures = new Dictionary<string, Creature>();
        foreach (var e in events)
        {
            if (e.Entry != entry || e.Guid == null)
                continue;
            if (e.Type == SniffEventType.Spawn)
                creatures.TryAdd(e.Guid, new Creature { SpawnMs = e.TimeMs });
            else if (e is { Type: SniffEventType.Chat, Text.Length: > 0 } && creatures.TryGetValue(e.Guid, out var speaker) && ++speaker.Count == 1)
                (speaker.Line, speaker.Pause) = (e, e.TimeMs - speaker.SpawnMs);
        }
        if (!creatures.TryGetValue(mainActor, out var main) || main.Count != 1 || main.Pause > SceneTrigger.MaxDelay)
            return null;
        var others = creatures.Where(c => c.Key != mainActor && c.Value.Count == 1 && long.Abs(c.Value.Pause - main.Pause) <= SamePauseMs).ToList();
        return others.Count == 0 ? null : new SpawnLines(others.Select(o => o.Key).ToHashSet(), others.Select(o => o.Value.Line!).Where(l => l.Text != main.Line!.Text).DistinctBy(l => l.Text).ToList());
    }
}
