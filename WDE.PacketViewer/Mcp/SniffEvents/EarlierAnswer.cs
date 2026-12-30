using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Drafts;

namespace WDE.PacketViewer.Mcp.SniffEvents;

/// <summary>What the main actor did right before the scene, as the answer to something else, e.g. it kneels when a quest is handed in, and the scene starts when the player accepts the next one.</summary>
/// <param name="Trigger">what it answers</param>
/// <param name="Steps">its times are the ones of the scene</param>
internal sealed record EarlierAnswer(SceneTrigger Trigger, IReadOnlyList<SceneStep> Steps)
{
    /// <summary>An answer comes sooner, also when the creature waits a moment before it walks off.</summary>
    private const int MaxDelayMs = 2000;

    /// <param name="events">of the sniff</param>
    /// <param name="mainActor">of the scene</param>
    /// <param name="sceneStart">from which the times of the steps count</param>
    /// <param name="before">the steps before the start of the scene, in the order of time</param>
    /// <returns>null = nothing tells why it did them</returns>
    public static EarlierAnswer? Find(IReadOnlyList<SniffEvent> events, string mainActor, long sceneStart, IReadOnlyList<SceneStep> before)
    {
        // (a line would need a group of texts which the scene doesn't take as well)
        if (before.Count == 0 || before.Any(s => s.Actor != mainActor || s.Kind == SceneStepKind.Talk))
            return null;
        var start = sceneStart + before[0].Time;
        if (SceneTrigger.Find(events, mainActor, new HashSet<string> { mainActor }, start) is not { IsGameObject: false } trigger || trigger.Entry != before[0].Entry ||
            trigger.Kind is not (SceneTriggerKind.QuestReward or SceneTriggerKind.QuestAccept or SceneTriggerKind.GossipSelect) || start - trigger.TimeMs is not (>= 0 and <= MaxDelayMs))
            return null;
        // (its times count from the first step of the scene, and the ones of a draft from its own first step)
        return new EarlierAnswer(trigger with { DelayMs = start - trigger.TimeMs }, [.. before.Select(s => s.At(s.Time - before[0].Time, null))]);
    }
}
