using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Drafts;

namespace WDE.PacketViewer.Extraction.Extractors;

/// <summary>Talks which are parts of one long scene: the next speakers are summoned, and are silent for a while.</summary>
internal static class SceneChains
{
    /// <summary>So long after the last line of a scene the next one can still belong to it.</summary>
    private const int LongestPauseMs = 30000;

    /// <param name="plays">of the scene</param>
    /// <param name="all">the scenes of the sniffs</param>
    /// <returns>the scene which goes on with this one, null = there is none</returns>
    public static SceneExtractor.Scene? Before(IReadOnlyList<SceneExtractor.Scene> plays, IReadOnlyList<SceneExtractor.Scene> all)
    {
        var scene = plays[0];
        // (with another start it is a scene of its own)
        if (scene.Trigger is { Kind: not SceneTriggerKind.Spawn })
            return null;
        var begins = scene.Trigger?.TimeMs ?? scene.StartMs;
        var actors = scene.Actors.ToHashSet();
        return all.Where(before => before.Sniff == scene.Sniff && !plays.Contains(before) && before.StartMs < begins && begins - before.Lines[^1].TimeMs <= LongestPauseMs
                && before.Actors.Exists(actors.Contains))
            .MaxBy(before => before.StartMs);
    }
}
