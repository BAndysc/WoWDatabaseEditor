using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>Creatures of one entry which say one line each, at the same time after the same start: it is one event with a random line, not a talk of them.</summary>
/// <param name="Start">what they answer: their spawn, or the player who clicks or talks to them</param>
/// <param name="Actors">the others which do the same as the main actor</param>
/// <param name="Lines">what they say instead of the line of the main actor</param>
public sealed record StartLines(SniffEventType Start, IReadOnlySet<string> Actors, IReadOnlyList<SniffEvent> Lines)
{
    /// <summary>The pause between the start and the line can differ that much.</summary>
    private const int SamePauseMs = 1500;

    private sealed class Creature
    {
        public required SniffEventType Start { get; set; }
        public required long StartMs { get; set; }
        public SniffEvent? Line { get; set; }
        public int Count { get; set; }

        public long Pause => Line!.TimeMs - StartMs;
    }

    /// <summary>The start, in the words of a note.</summary>
    public string What => Start == SniffEventType.Spawn ? "right after their spawn" : "right after the player clicks or talks to them";

    /// <returns>null = the main actor does something else, or nobody does the same</returns>
    public static StartLines? Find(IReadOnlyList<SniffEvent> events, string mainActor, uint entry)
    {
        var creatures = new Dictionary<string, Creature>();
        foreach (var e in events)
        {
            if (e.Entry != entry || e.Guid == null)
                continue;
            var speaker = creatures.GetValueOrDefault(e.Guid);
            if (e.Type == SniffEventType.Spawn && speaker == null || IsByPlayer(e.Type) && speaker is not { Count: > 0 })
            {
                if (speaker == null)
                    creatures.Add(e.Guid, new Creature { Start = e.Type, StartMs = e.TimeMs });
                else
                    (speaker.Start, speaker.StartMs) = (e.Type, e.TimeMs);
            }
            else if (e is { Type: SniffEventType.Chat, Text.Length: > 0 } && speaker != null && ++speaker.Count == 1)
                speaker.Line = e;
        }
        if (!creatures.TryGetValue(mainActor, out var main) || main.Count != 1 || main.Pause > SceneTrigger.MaxDelay)
            return null;
        var others = creatures.Where(c => c.Key != mainActor && c.Value.Count == 1 && c.Value.Start == main.Start && long.Abs(c.Value.Pause - main.Pause) <= SamePauseMs).ToList();
        return others.Count == 0 ? null
            : new StartLines(main.Start, others.Select(o => o.Key).ToHashSet(), others.Select(o => o.Value.Line!).Where(l => l.Text != main.Line!.Text).DistinctBy(l => l.Text).ToList());
    }

    private static bool IsByPlayer(SniffEventType type) => type is SniffEventType.PlayerSpellClick or SniffEventType.PlayerTextEmote or SniffEventType.GossipHello or SniffEventType.GossipSelect;
}
