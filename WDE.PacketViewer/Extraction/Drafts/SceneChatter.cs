using System;
using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>Finds who talks to itself all day long and only stood next to a scene: it says the same line at other times, too, when nobody else does what is done in the scene.</summary>
public static class SceneChatter
{
    /// <summary>Another play of the scene has the other steps so close to it.</summary>
    private const int SamePlayMs = 60_000;

    /// <param name="steps">of the scene, without the chatter afterwards</param>
    /// <param name="events">of the sniff</param>
    /// <param name="mainActor">its lines are the scene</param>
    /// <param name="fromPacket">of the scene</param>
    /// <param name="toPacket">of the scene</param>
    public static IReadOnlyList<LeftOutSteps> Remove(List<SceneStep> steps, IReadOnlyList<SniffEvent> events, string mainActor, int fromPacket, int toPacket)
    {
        var suspects = steps.Where(s => s.Kind == SceneStepKind.Talk && s.Actor != null && s.Actor != mainActor).ToList();
        if (suspects.Count == 0)
            return [];
        var outside = events.Where(e => e is { Type: SniffEventType.Chat or SniffEventType.Emote or SniffEventType.SpellCast, Entry: not null } && (e.Packet < fromPacket || e.Packet > toPacket)).ToList();
        var chatter = suspects.Where(IsChatter).ToHashSet();
        return LeftOutSteps.Remove(steps, chatter.Contains, "it says the same at other times, too, without this scene: a timer of its own does it", "lines");

        bool IsChatter(SceneStep step)
        {
            var others = steps.Where(s => s.Kind is SceneStepKind.Talk or SceneStepKind.Emote or SceneStepKind.Cast && s.Actor != step.Actor).ToList();
            return others.Count > 0 && outside.Exists(e => e.Guid == step.Actor && IsSame(step, e) &&
                                                           !outside.Exists(o => Math.Abs(o.TimeMs - e.TimeMs) <= SamePlayMs && others.Exists(s => s.Entry == o.Entry && IsSame(s, o))));
        }
    }

    private static bool IsSame(SceneStep step, SniffEvent e) => step.Kind switch
    {
        SceneStepKind.Talk => e is { Type: SniffEventType.Chat, Text: { } text } && step.Texts.Contains(text),
        SceneStepKind.Emote => e.Type == SniffEventType.Emote && e.Emote == step.Id,
        SceneStepKind.Cast => e.Type == SniffEventType.SpellCast && e.Spell == step.Id,
        _ => false
    };
}
