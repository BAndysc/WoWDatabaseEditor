using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Extractors;

/// <summary>The player did what starts a scene, and the scene did not come: something else has to be true as well.</summary>
/// <param name="Kind">of the trigger</param>
/// <param name="Before">the packets in which nothing came, before the first play</param>
/// <param name="After">the same, after it</param>
/// <param name="Step">the last thing which the player did for a quest between the last miss and the first play, or before the play when there was no miss.
/// Null = there was none</param>
internal sealed record SceneTriggerMisses(SceneTriggerKind Kind, IReadOnlyList<int> Before, IReadOnlyList<int> After, SniffEvent? Step)
{
    /// <summary>The player is still there and does it once more, while the scene is played: nothing has to come then.</summary>
    private const int SameVisitMs = 60_000;

    /// <param name="events">of the sniff</param>
    /// <param name="plays">of one scene, only the ones in the sniff</param>
    /// <returns>null = the trigger is of another kind, which happens only once or has its own conditions</returns>
    public static SceneTriggerMisses? Find(IReadOnlyList<SniffEvent> events, IReadOnlyList<SceneExtractor.Scene> plays)
    {
        if (plays.Where(p => p.Trigger != null).MinBy(p => p.StartMs) is not { } first || CauseOf(first.Trigger!) is not { } trigger)
            return null;
        var starts = plays.Select(p => p.StartMs).ToList();
        List<int> before = [], after = [];
        long lastMiss = long.MinValue;
        foreach (var e in events)
        {
            if (SceneTrigger.Of(e) is not { } found || !IsSame(found, trigger) || starts.Exists(s => e.TimeMs >= s - SceneTrigger.MaxDelay && e.TimeMs <= s + SameVisitMs))
                continue;
            if (e.TimeMs < first.StartMs)
            {
                before.Add(e.Packet);
                lastMiss = e.TimeMs;
            }
            else
                after.Add(e.Packet);
        }
        var step = events.LastOrDefault(e => e.TimeMs > lastMiss && e.TimeMs <= trigger.TimeMs && e.Quest is > 0
            && e.Type is SniffEventType.QuestAccept or SniffEventType.QuestObjectivesComplete or SniffEventType.QuestReward);
        return new SceneTriggerMisses(trigger.Kind, before, after, step);
    }

    /// <summary>What the player can do again and again. Of a summoned actor what brought it.</summary>
    private static SceneTrigger? CauseOf(SceneTrigger trigger) => trigger switch
    {
        { Kind: SceneTriggerKind.AreaTrigger or SceneTriggerKind.UseGameObject } => trigger,
        { Kind: SceneTriggerKind.Spawn, Before: { Kind: SceneTriggerKind.AreaTrigger or SceneTriggerKind.UseGameObject } before } => before,
        _ => null
    };

    private static bool IsSame(SceneTrigger one, SceneTrigger other) => one.Kind == other.Kind && one.Id == other.Id && one.Entry == other.Entry;

    /// <returns>null = nothing worth to be told</returns>
    public async Task<string?> Describe(IDatabaseProvider database)
    {
        var quest = Step is { } step ? $"{await database.NamedQuest(step.Quest!.Value)} was {VerbOf(step.Type)} (packet {step.Packet})" : null;
        if (Before.Count > 0)
            return $"The player did the same {Before.Count.Times()} before, and nothing came (packets {Before.First(ShownItems.InNote, p => p.ToString())}): the start needs a condition. " +
                   (quest != null ? $"Since then {quest}, so probably that is it" : "What changed since then is not known");
        if (quest == null && After.Count == 0)
            return null;
        return $"Everybody who {(Kind == SceneTriggerKind.AreaTrigger ? "comes there" : "uses the object")} would start it: it needs a condition" + (quest != null ? $". The last thing before it was that {quest}" : "") +
               (After.Count > 0 ? $". Later nothing came any more (packets {After.First(ShownItems.InNote, p => p.ToString())}), so it is played only once, or not again for some time" : "");
    }

    private static string VerbOf(SniffEventType step) => step switch
    {
        SniffEventType.QuestAccept => "taken",
        SniffEventType.QuestReward => "rewarded",
        _ => "completed"
    };
}
