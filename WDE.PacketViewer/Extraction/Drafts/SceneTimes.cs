using System.Collections.Generic;
using System.Linq;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>
/// The server updates its scripts only some times a second and the packets come with a lag: a pause of 0.176 s is none,
/// and one of 3.6 s was written as 3.5 s. The times are rounded from the start of the script, so the error does not grow.
/// </summary>
public static class SceneTimes
{
    /// <summary>The steps as a script does them.</summary>
    /// <param name="steps">as they were seen</param>
    /// <param name="startMs">of the script, in the time of the scene</param>
    /// <returns>the same ones in the same order, with other times</returns>
    public static List<SceneStep> Round(IReadOnlyList<SceneStep> steps, long startMs)
    {
        var rounded = new Dictionary<long, long>();
        long first = startMs, last = startMs;
        foreach (var time in steps.Select(s => s.Time).Concat(steps.Select(s => s.AppearedAt).OfType<long>()).Where(t => t >= startMs).Distinct().Order())
        {
            if (time - first >= TimeRounding.TogetherMs)
                (first, last) = (time, startMs + TimeRounding.Nearest(time - startMs));
            rounded[time] = last;
        }
        return [.. steps.Select(s => s.At(Of(s.Time), s.AppearedAt is { } appeared ? Of(appeared) : null))];

        // (what was before the start is only in an order)
        long Of(long time) => rounded.GetValueOrDefault(time, time);
    }

    /// <summary>The trigger whose script summons the main actor some time later.</summary>
    public static SceneTrigger? Round(SceneTrigger? trigger) => trigger?.Summon is { } summon
        ? trigger with { Summon = summon with { Step = summon.Step.At(TimeRounding.Pause(summon.Step.Time), summon.Step.AppearedAt) } }
        : trigger;
}
