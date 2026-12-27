using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>What the draft of a scene can't show, for the one who reviews it.</summary>
public static class SceneNotes
{
    private const int MaxShown = 5;

    public static string NoAnimKit(SceneStep step) => $"{step.Entry} plays the animation kit {step.Id} at {step.Time} ms (packet {step.Packet}): the scripts of this core can't do it, it is left out";

    /// <summary>Actors which came together with the main one: no step of the draft summons them.</summary>
    /// <param name="events">of the sniff</param>
    /// <param name="actors">the guids, the main one first</param>
    /// <param name="startMs">when the scene starts in the sniff</param>
    public static IEnumerable<string> OfSpawnsBefore(IReadOnlyList<SniffEvent> events, IReadOnlyList<string> actors, long startMs)
    {
        for (int i = SceneTrigger.LowerBound(events, startMs - SceneTrigger.MaxDelay); i < events.Count && events[i].TimeMs <= startMs; ++i)
            if (events[i] is { Type: SniffEventType.Spawn, Guid: { } guid } e && guid != actors[0] && actors.Contains(guid))
                yield return $"{e.Entry} is spawned {(startMs - e.TimeMs) / 1000f:0.#} s before the first step (packet {e.Packet}): the draft doesn't summon it, check that something does";
    }

    /// <summary>A fight has no fixed times: what the actors do in one, and after somebody dies, must not wait for the steps before it.</summary>
    /// <param name="events">of the sniff</param>
    /// <param name="actors">the guids</param>
    /// <param name="fromPacket">the first packet of the scene</param>
    /// <param name="toPacket">the last packet of the scene</param>
    /// <param name="startMs">when the scene starts in the sniff</param>
    public static IEnumerable<string> OfFights(IReadOnlyList<SniffEvent> events, IReadOnlySet<string> actors, int fromPacket, int toPacket, long startMs)
    {
        var inScene = events.Where(e => e.Packet >= fromPacket && e.Packet <= toPacket && e.Guid != null && actors.Contains(e.Guid) && e.Entry != null).ToList();
        var lastStep = inScene.Where(SceneBuilder.IsStep).Select(e => e.Packet).DefaultIfEmpty().Max();
        foreach (var death in inScene.Where(e => e.Type == SniffEventType.Death && e.Packet < lastStep).Take(MaxShown))
            yield return $"{death.Entry} dies at {death.TimeMs - startMs} ms (packet {death.Packet}): the draft goes on at a fixed time. Start what comes after it from the event of the death";
        foreach (var casts in inScene.Where(e => e is { Type: SniffEventType.SpellCast or SniffEventType.SpellCastStart, InCombat: true, Spell: not null }).GroupBy(e => e.Entry!.Value).Take(MaxShown))
            yield return $"{casts.Key} fights in these packets and casts {string.Join(", ", casts.Select(c => c.Spell!.Value).Distinct())} in the fight: rather the script of its fights casts them (sniff_creature_draft), leave them out of the scene";
    }
}
