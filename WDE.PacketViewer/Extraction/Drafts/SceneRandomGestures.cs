using System;
using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>Creatures which talk without words play a random gesture each time: other plays of the scene have other ones at the same moments.</summary>
internal static class SceneRandomGestures
{
    /// <summary>So exactly the same moment comes again, in milliseconds.</summary>
    private const int SameMomentMs = 2000;
    /// <summary>In percent of the gestures which another play has, too: with fewer differences one of the plays is an exception.</summary>
    private const int MostDiffer = 50;
    private const int FewestCompared = 3;

    /// <summary>Lets the steps play a random one of the gestures of their actor.</summary>
    /// <param name="steps">of the scene</param>
    /// <param name="sceneStart">when it starts in the sniff</param>
    /// <param name="plays">all of them</param>
    /// <param name="events">of the sniff</param>
    /// <returns>what to tell about it</returns>
    public static IEnumerable<string> Merge(IReadOnlyList<SceneStep> steps, long sceneStart, IReadOnlyList<SceneBuilder.ScenePlay> plays, IReadOnlyList<SniffEvent> events)
    {
        if (plays.All(p => p.IsScene || !p.HasOtherGestures))
            yield break;
        foreach (var ofActor in steps.Where(s => s is { Kind: SceneStepKind.Emote, Actor: not null }).GroupBy(s => s.Actor!))
        {
            var played = events.Where(e => e is { Type: SniffEventType.Emote, Emote: > 0 } && e.Guid == ofActor.Key).ToList();
            var times = ofActor.CountBy(s => s.Id).ToDictionary();
            var (compared, different) = (0, 0);
            foreach (var play in plays.Where(p => p is { IsScene: false, HasOtherGestures: true }))
                foreach (var step in ofActor)
                    if (GestureAt(played, play, step.Time + sceneStart) is { } other)
                    {
                        ++compared;
                        times[other] = times.GetValueOrDefault(other) + 1;
                        if (other != step.Id)
                            ++different;
                    }
            if (compared < FewestCompared || !Amounts.IsAtLeast(different, compared, MostDiffer))
                continue;
            var gestures = times.OrderByDescending(t => t.Value).Select(t => t.Key).ToList();
            foreach (var step in ofActor)
                step.OtherEmotes = [.. gestures.Where(g => g != step.Id)];
            yield return $"{ofActor.First().Entry} plays random gestures: {different} of {compared} are others in the other plays. The draft plays a random one of {string.Join(", ", gestures)} each time";
        }
    }

    private static uint? GestureAt(IReadOnlyList<SniffEvent> played, SceneBuilder.ScenePlay play, long sceneTime) =>
        played.Select(e => (Emote: (uint)e.Emote!.Value, Away: Math.Abs(play.ToSceneTime(e.TimeMs) - sceneTime))).Where(e => e.Away <= SameMomentMs)
            .OrderBy(e => e.Away).Select(e => (uint?)e.Emote).FirstOrDefault();
}
