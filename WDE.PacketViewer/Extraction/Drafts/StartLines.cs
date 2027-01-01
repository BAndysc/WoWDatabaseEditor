using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>Creatures of one entry which say one line each, at the same time after the same start: it is one event with a random line, not a talk of them.</summary>
/// <param name="Start">what they answer: their spawn, a spell, or the player who clicks or talks to them</param>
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
        /// <summary>Of a hit.</summary>
        public uint? Spell { get; set; }
        public SniffEvent? Line { get; set; }
        public int Count { get; set; }

        public long Pause => Line!.TimeMs - StartMs;
    }

    /// <summary>The entry of who died, when that is the start.</summary>
    public uint? Dead { get; init; }

    /// <summary>The spell of the player which hits them, when that is the start.</summary>
    public uint? Hit { get; init; }

    /// <summary>The start, in the words of a note.</summary>
    public string What => Hit is { } spell ? $"after the spell {spell} of the player hits them" : Dead is { } dead ? $"after the death of {dead}" : Start == SniffEventType.Spawn ? "right after their spawn" : "right after the player clicks or talks to them";

    /// <summary>The main actor waits for the death of somebody, like others of its entry.</summary>
    /// <param name="sniff">with all of them</param>
    /// <param name="mainActor">the guid</param>
    /// <param name="entry">of the main actor</param>
    /// <returns>null = it does not</returns>
    internal static StartLines? FindAfterDeath(SniffEventCollector sniff, string mainActor, uint entry)
    {
        if (new DeathAnswerFinder([sniff]).Of(entry) is not { } found || found.Answers.FirstOrDefault(a => a.Line.Guid == mainActor).Line is not { } own)
            return null;
        var others = found.Answers.Where(a => a.Line.Guid != mainActor).Select(a => a.Line).ToList();
        return new StartLines(SniffEventType.Death, others.Select(l => l.Guid!).ToHashSet(), [.. others.Where(l => l.Text != own.Text).DistinctBy(l => l.Text)]) { Dead = found.Dead };
    }

    /// <returns>null = the main actor does something else, or nobody does the same</returns>
    public static StartLines? Find(IReadOnlyList<SniffEvent> events, string mainActor, uint entry)
    {
        var creatures = new Dictionary<string, Creature>();
        var ofEntry = events.Where(e => e.Entry == entry && e.Guid != null).Select(e => e.Guid!).ToHashSet();
        foreach (var e in events)
        {
            if (SceneTrigger.IsSpellOfPlayer(e))
                foreach (var guid in (e.Targets ?? []).Prepend(e.Target).OfType<string>().Where(ofEntry.Contains).Distinct())
                    AddHit(guid, e);
            if (e.Entry != entry || e.Guid == null)
                continue;
            var speaker = creatures.GetValueOrDefault(e.Guid);
            if (e.Type == SniffEventType.Spawn && speaker == null || IsByPlayer(e.Type) && speaker is not { Count: > 0 })
            {
                if (speaker == null)
                    creatures.Add(e.Guid, new Creature { Start = e.Type, StartMs = e.TimeMs });
                else
                    (speaker.Start, speaker.StartMs, speaker.Spell) = (e.Type, e.TimeMs, null);
            }
            else if (e is { Type: SniffEventType.Chat, Text.Length: > 0 } && speaker != null && ++speaker.Count == 1)
                speaker.Line = e;
        }
        // (what it says in a fight has nothing to do with the spell)
        if (!creatures.TryGetValue(mainActor, out var main) || main.Count != 1 || main.Pause > SceneTrigger.MaxDelay || IsOfFight(main))
            return null;
        var others = creatures.Where(c => c.Key != mainActor && c.Value.Count == 1 && c.Value.Start == main.Start && c.Value.Spell == main.Spell && !IsOfFight(c.Value) && long.Abs(c.Value.Pause - main.Pause) <= SamePauseMs).ToList();
        return others.Count == 0 ? null
            : new StartLines(main.Start, others.Select(o => o.Key).ToHashSet(), others.Select(o => o.Value.Line!).Where(l => l.Text != main.Line!.Text).DistinctBy(l => l.Text).ToList()) { Hit = main.Spell };

        void AddHit(string guid, SniffEvent hit)
        {
            if (!creatures.TryGetValue(guid, out var creature))
                creatures.Add(guid, creature = new Creature { Start = hit.Type, StartMs = hit.TimeMs });
            // (a click on it can cast the spell)
            else if (creature.Count > 0 || IsByPlayer(creature.Start) && hit.TimeMs - creature.StartMs <= SceneTrigger.MaxDelay)
                return;
            (creature.Start, creature.StartMs, creature.Spell) = (hit.Type, hit.TimeMs, hit.Spell);
        }
    }

    private static bool IsOfFight(Creature creature) => creature is { Spell: not null, Line.InCombat: true };

    private static bool IsByPlayer(SniffEventType type) => type is SniffEventType.PlayerSpellClick or SniffEventType.PlayerTextEmote or SniffEventType.GossipHello or SniffEventType.GossipSelect;
}
