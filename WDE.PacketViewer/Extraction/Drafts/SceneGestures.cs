using System;
using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>Finds the actors who move their hands all the time, also before and after the scene: a timer with random emotes does it, and not the scene.</summary>
public static class SceneGestures
{
    /// <summary>So long before and after the scene.</summary>
    private const int HabitMs = 120_000;
    /// <summary>So many emotes in that time, and so many different ones.</summary>
    private const int ManyGestures = 4, FewestDifferent = 2;
    /// <summary>An emote so close to a line belongs to a talk, maybe to another play of the scene.</summary>
    private const int WithLineMs = 5000;

    /// <param name="steps">of the scene, without the gestures afterwards</param>
    /// <param name="events">of the sniff</param>
    /// <param name="fromPacket">of the scene</param>
    /// <param name="toPacket">of the scene</param>
    public static IReadOnlyList<LeftOutSteps> Remove(List<SceneStep> steps, IReadOnlyList<SniffEvent> events, int fromPacket, int toPacket)
    {
        var actors = steps.Where(s => s is { Kind: SceneStepKind.Emote, Actor: not null }).Select(s => s.Actor!).ToHashSet();
        if (actors.Count == 0 || events.TimeOfPacket(fromPacket) is not { } start)
            return [];
        var end = events.TimeOfPacket(toPacket) ?? events[^1].TimeMs;
        var everybody = steps.Select(s => s.Actor).OfType<string>().ToHashSet();
        var lines = new List<long>();
        var gestures = new List<SniffEvent>();
        for (int i = events.FirstAt(start - HabitMs - WithLineMs); i < events.Count && events[i].TimeMs <= end + HabitMs + WithLineMs; ++i)
        {
            if (events[i] is not { Guid: { } guid } e || e.Packet >= fromPacket && e.Packet <= toPacket)
                continue;
            if (e.Type == SniffEventType.Chat && everybody.Contains(guid))
                lines.Add(e.TimeMs);
            else if (e.Type == SniffEventType.Emote && actors.Contains(guid))
                gestures.Add(e);
        }
        gestures.RemoveAll(e => lines.Exists(line => Math.Abs(line - e.TimeMs) <= WithLineMs));
        var habitual = gestures.GroupBy(e => e.Guid!).Where(g => g.Count() >= ManyGestures && g.Select(e => e.Emote).Distinct().Count() >= FewestDifferent).Select(g => g.Key).ToHashSet();
        return LeftOutSteps.Remove(steps, s => s.Kind == SceneStepKind.Emote && s.Actor is { } actor && habitual.Contains(actor),
            "it plays such ones all the time, also before and after the scene: sniff_creature_draft drafts the timer", "emotes");
    }
}
