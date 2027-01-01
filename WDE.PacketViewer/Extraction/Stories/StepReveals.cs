using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Stories;

/// <summary>What the player sees only since a step of a quest, e.g. the fires and fireworks after it: invisible before, or in another phase.</summary>
internal sealed class StepReveals
{
    /// <summary>The answer of the server to the step.</summary>
    private const int AtOnceMs = 1000;
    /// <summary>One alone can have come into sight by chance.</summary>
    private const int ManyAtOnce = 3;
    /// <summary>With more of them the whole place is another one, and not only of the quest.</summary>
    private const int MostEntries = 8;

    public readonly record struct Thing(uint Entry, bool IsGameObject);

    private readonly IReadOnlyList<SniffEvent> events;
    /// <summary>When each came into sight the first time.</summary>
    private readonly Dictionary<Thing, long> firstSeen = new();

    /// <param name="events">of the sniff, in the order of time</param>
    public StepReveals(IReadOnlyList<SniffEvent> events)
    {
        this.events = events;
        foreach (var e in events)
            if (e is { Type: SniffEventType.InRange or SniffEventType.Spawn, Entry: { } entry })
                firstSeen.TryAdd(new Thing(entry, !e.IsOfCreature), e.TimeMs);
    }

    /// <param name="scene">of a quest</param>
    /// <param name="all">what the player did in the sniff: only the last step before it lets something appear</param>
    /// <returns>how many of each came into sight right after the player did it, or got credit for it</returns>
    public IReadOnlyDictionary<Thing, int> Of(QuestScene scene, IReadOnlyList<QuestScene> all)
    {
        var found = new Dictionary<Thing, int>();
        var next = all.Where(other => other.Trigger.Packet > scene.Trigger.Packet).Select(other => other.Trigger.TimeMs).DefaultIfEmpty(long.MaxValue).Min();
        if (scene.Step != QuestStep.Action)
            Add(found, scene.Trigger.TimeMs, next);
        var (from, to) = scene.Ranges[0];
        for (int i = events.FirstOfPacket(from); i < events.Count && events[i].Packet <= to; ++i)
            if (events[i] is { Type: SniffEventType.QuestKillCredit or SniffEventType.QuestPlaceExplored or SniffEventType.QuestObjectivesComplete } credit && credit.Quest == scene.Quest)
                Add(found, credit.TimeMs, next);
        return found.Count <= MostEntries ? found : new Dictionary<Thing, int>();
    }

    private void Add(Dictionary<Thing, int> found, long moment, long next)
    {
        var seen = new Dictionary<Thing, int>();
        for (int i = events.FirstAt(moment); i < events.Count && events[i].TimeMs <= moment + AtOnceMs && events[i].TimeMs < next; ++i)
            if (events[i] is { Type: SniffEventType.InRange, Entry: { } entry } e && new Thing(entry, !e.IsOfCreature) is var thing && firstSeen[thing] >= moment)
                seen[thing] = seen.GetValueOrDefault(thing) + 1;
        foreach (var (thing, count) in seen.Where(s => s.Value >= ManyAtOnce))
            found.TryAdd(thing, count);
    }
}
