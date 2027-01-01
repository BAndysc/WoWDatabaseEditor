using System.Collections.Generic;
using System.Linq;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>
/// The server updates its scripts only some times a second and the packets come with a lag: a pause of 0.176 s is none,
/// and one of 3.6 s was written as 3.5 s. The times are rounded from the start of the script, so the error does not grow.
/// </summary>
public static class SceneTimes
{
    /// <summary>The next step can be told a bit before the end of the way.</summary>
    private const int LagMs = 100;

    /// <summary>The steps as a script does them.</summary>
    /// <param name="steps">as they were seen</param>
    /// <param name="startMs">of the script, in the time of the scene</param>
    /// <returns>the same ones in the same order, with other times</returns>
    public static List<SceneStep> Round(IReadOnlyList<SceneStep> steps, long startMs)
    {
        var rounded = new Dictionary<long, long>();
        var ways = WaysBefore(steps);
        long first = startMs, last = startMs;
        foreach (var time in steps.Select(s => s.Time).Concat(steps.Select(s => s.AppearedAt).OfType<long>()).Where(t => t >= startMs).Distinct().Order())
        {
            if (time - first >= TimeRounding.TogetherMs)
                (first, last) = (time, startMs + TimeRounding.Nearest(time - startMs));
            if (ways.TryGetValue(time, out var way) && (WaitsItself(way) ? Of(way.Time) >= last : Of(way.Time) + way.MovesMs > last))
                last = startMs + TimeRounding.Up((int)(Of(way.Time) + way.MovesMs - startMs));
            rounded[time] = last;
        }
        return [.. steps.Select(s => s.At(Of(s.Time), s.AppearedAt is { } appeared ? Of(appeared) : null))];

        // (what was before the start is only in an order)
        long Of(long time) => rounded.GetValueOrDefault(time, time);
    }

    /// <summary>After a way to a thing the script waits for the arrival: only what comes then must not have the time of its start.</summary>
    private static bool WaitsItself(SceneStep way) => way.Goal != null || way.WaitsForArrival;

    /// <summary>Who still walks doesn't turn, and casts nothing which takes time: the ways which are over when it does that.</summary>
    /// <returns>by the time of what comes after the way</returns>
    private static Dictionary<long, SceneStep> WaysBefore(IReadOnlyList<SceneStep> steps)
    {
        var (ways, found) = (new Dictionary<string, SceneStep>(), new Dictionary<long, SceneStep>());
        for (int i = 0; i < steps.Count; ++i)
        {
            var step = steps[i];
            if (step.Actor is not { } actor)
                continue;
            if (step.Kind is SceneStepKind.Move or SceneStepKind.Jump)
                ways.Remove(actor);
            // (after a long way the script waits for the arrival itself)
            if (step.Kind == SceneStepKind.Move && !SceneWay.IsLong(steps, i, out _))
                ways[actor] = step;
            else if (ways.TryGetValue(actor, out var way) && (WaitsItself(way) || step.Kind is SceneStepKind.Turn or SceneStepKind.Cast))
            {
                var isThere = step.Time >= way.Time + way.MovesMs - LagMs && (step.Time > way.Time || !WaitsItself(way));
                if (isThere)
                    found.TryAdd(step.Time, way);
                if (isThere || !WaitsItself(way))
                    ways.Remove(actor);
            }
        }
        return found;
    }

    /// <summary>The trigger whose script summons the main actor some time later.</summary>
    public static SceneTrigger? Round(SceneTrigger? trigger) => trigger?.Summon is { } summon
        ? trigger with { Summon = summon with { Step = summon.Step.At(TimeRounding.Pause(summon.Step.Time), summon.Step.AppearedAt) } }
        : trigger;
}
