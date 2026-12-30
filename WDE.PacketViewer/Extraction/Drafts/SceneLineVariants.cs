using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>After other starts of the scene the creature says something else at the same moment: the server takes a random line of the group.</summary>
/// <param name="Line">of the scene</param>
/// <param name="AtMs">when it is said in the scene</param>
/// <param name="Instead">the first one of each other text</param>
public sealed record SceneLineVariants(string Line, long AtMs, IReadOnlyList<SniffEvent> Instead)
{
    /// <summary>The server looks at its timers only from time to time.</summary>
    private const int SameMomentMs = 400;

    public string Note => $"'{Line}' at {AtMs} ms: after the same start it said other lines at this moment: {string.Join(", ", Instead.Select(i => $"'{i.Text}' (packet {i.Packet})"))}. " +
        "The draft has only the one of this scene: put them all into one text group, a random one is said then";

    /// <param name="events">of the sniff</param>
    /// <param name="entry">the main actor</param>
    /// <param name="steps">of the scene</param>
    /// <param name="trigger">the start of the scene</param>
    /// <param name="startMs">when the first step is in the sniff</param>
    public static IEnumerable<SceneLineVariants> Find(IReadOnlyList<SniffEvent> events, uint entry, IReadOnlyList<SceneStep> steps, SceneTrigger trigger, long startMs)
    {
        var lines = steps.Where(s => s is { Kind: SceneStepKind.Talk, Text.Length: > 0 } && s.Entry == entry).ToList();
        if (lines.Count == 0)
            yield break;
        var ofScene = steps.Where(s => s.Kind == SceneStepKind.Talk).Select(s => s.Text).ToHashSet();
        var otherStarts = events.Where(e => e.TimeMs != trigger.TimeMs && SceneTrigger.Of(e)?.Cause == trigger.Cause).Select(e => e.TimeMs).Distinct().ToList();
        foreach (var line in lines)
        {
            var after = startMs + line.Time - trigger.TimeMs;
            var instead = otherStarts.SelectMany(start => Around(events, start + after)).Where(e => e is { Type: SniffEventType.Chat, Text.Length: > 0 } && e.Entry == entry && !ofScene.Contains(e.Text))
                .DistinctBy(e => e.Text).ToList();
            if (instead.Count > 0)
                yield return new SceneLineVariants(line.Text!, line.Time, instead);
        }
    }

    private static IEnumerable<SniffEvent> Around(IReadOnlyList<SniffEvent> events, long time)
    {
        for (int i = events.FirstAt(time - SameMomentMs); i < events.Count && events[i].TimeMs <= time + SameMomentMs; ++i)
            yield return events[i];
    }
}
