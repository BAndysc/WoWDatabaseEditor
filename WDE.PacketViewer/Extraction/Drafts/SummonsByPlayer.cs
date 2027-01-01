using System;
using System.Collections.Generic;
using System.Linq;
using WDE.Common.Services;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>In the middle of a scene the player casts a spell which nobody asked for, and it summons an actor: a script makes the player cast it.</summary>
public static class SummonsByPlayer
{
    /// <summary>An actor casts a spell on the player, and its script on the server makes the player cast the other one: that long before it.</summary>
    private const int OrderMs = 3000;
    /// <summary>The player used an item for it at most so long before: the scene can begin while the player still casts.</summary>
    private const int LongestCastMs = 10_000;

    /// <param name="steps">of the scene in their order, get the casts</param>
    /// <param name="sceneStart">the time of the first step in the sniff</param>
    /// <param name="actors">the guids, the main one first</param>
    /// <param name="objects">all objects of the sniff by the guid</param>
    /// <param name="events">of the sniff</param>
    /// <param name="spells">for the names</param>
    /// <param name="notes">each cast is explained</param>
    public static void Add(List<SceneStep> steps, long sceneStart, IReadOnlyList<string> actors, IReadOnlyDictionary<string, SniffObjectInfo> objects,
        IReadOnlyList<SniffEvent> events, IDbcSpellService spells, List<string> notes)
    {
        var bySteps = SceneNotes.SummonedBy(steps, actors, objects, spells);
        var summoned = actors.Skip(1).Where(a => !bySteps.Contains(a) && objects[a].CreatedBySpell is > 0).GroupBy(a => objects[a].CreatedBySpell!.Value).ToList();
        foreach (var together in summoned)
        {
            var (spell, first) = (together.Key, steps.FirstOrDefault(s => s.Actor != null && together.Contains(s.Actor)));
            if (first is not { AppearedAt: > 0 and var appeared } || FindCast(spell, sceneStart, sceneStart + appeared, events) is not { } cast)
                continue;
            var time = cast.TimeMs - sceneStart;
            var order = FindOrder(cast, events) is { } ordered ? steps.LastOrDefault(s => s.Kind == SceneStepKind.Cast && s.Id == ordered.Spell && s.Actor == ordered.Guid && s.Time <= time) : null; // (the step can be of the packet in which the cast began)
            var caster = order ?? steps.FirstOrDefault(s => s.Actor == actors[0]);
            if (caster == null)
                continue;
            var at = steps.FindIndex(s => s.Time > time || s.Actor != null && together.Contains(s.Actor));
            steps.Insert(at == -1 ? steps.Count : at, new SceneStep
            {
                Kind = SceneStepKind.PlayerCast, Entry = caster.Entry, Actor = caster.Actor, AppearedAt = caster.AppearedAt, Id = spell, TargetsPlayer = true, Packet = cast.Packet,
                // (the packets of one moment are some ms apart, and the summoned ones can come before all of them)
                Time = at == -1 ? time : Math.Min(time, steps[at].Time)
            });
            notes.Add($"The player casts {spells.Named(spell)} at {time} ms (packet {cast.Packet}), which summons {string.Join(", ", together.Select(a => objects[a].Entry).Distinct())}: " +
                (order != null ? $"on the original server {spells.Named(order.Id)} of {order.Entry} makes the player do it, which needs a script of that spell (spell_script_names). " +
                    "When yours has none, the draft does it on its own; when it has one, take the cast of the player out of the draft"
                    : "no item was used, so a script makes the player do it, and the draft does it with the one of " + caster.Entry));
        }
    }

    /// <summary>A step of another actor makes the player cast what summons the main one: with the script on the main one nothing would ever begin.</summary>
    /// <param name="steps">of the scene</param>
    /// <param name="sceneStart">the time of the first step in the sniff</param>
    /// <param name="main">the main actor</param>
    /// <param name="objects">all objects of the sniff by the guid</param>
    /// <param name="events">of the sniff</param>
    /// <returns>the guid of the other actor, null = there is none</returns>
    public static string? CallerOf(IReadOnlyList<SceneStep> steps, long sceneStart, string main, IReadOnlyDictionary<string, SniffObjectInfo> objects, IReadOnlyList<SniffEvent> events)
    {
        if (objects[main] is not { CreatedBySpell: > 0 and var spell, FirstPacket: var appears })
            return null;
        var spawn = events.FirstOfPacket(appears);
        if (spawn >= events.Count || FindCast(spell, sceneStart, events[spawn].TimeMs, events) is not { } cast || FindOrder(cast, events) is not { Guid: { } caller } order || caller == main)
            return null;
        return steps.Any(s => s.Kind == SceneStepKind.Cast && s.Actor == caller && s.Id == order.Spell) ? caller : null;
    }

    /// <summary>The last spell of a creature on the player before it.</summary>
    private static SniffEvent? FindOrder(SniffEvent cast, IReadOnlyList<SniffEvent> events)
    {
        SniffEvent? order = null;
        for (int i = events.FirstAt(cast.TimeMs - OrderMs); i < events.Count && events[i] != cast; ++i)
            if (events[i] is { Type: SniffEventType.SpellCast, IsOfCreature: true, ByPlayer: not true } e && cast.Guid is { } player && e.IsOn(player))
                order = e;
        return order;
    }

    /// <summary>The player used an item with the spell, and the cast ended until then.</summary>
    public static bool IsByItem(uint spell, long until, IReadOnlyList<SniffEvent> events)
    {
        for (int i = events.FirstAt(until - LongestCastMs); i < events.Count && events[i].TimeMs <= until; ++i)
            if (events[i].Spell == spell && events[i].Type == SniffEventType.PlayerUseItem)
                return true;
        return false;
    }

    /// <returns>null = nobody cast it in the scene, or the player used an item for it</returns>
    private static SniffEvent? FindCast(uint spell, long from, long until, IReadOnlyList<SniffEvent> events)
    {
        SniffEvent? cast = null;
        for (int i = events.FirstAt(from); i < events.Count && events[i].TimeMs <= until; ++i)
            if (events[i].Spell == spell && SceneTrigger.IsSpellOfPlayer(events[i]))
                cast = events[i];
        return cast != null && IsByItem(spell, cast.TimeMs, events) ? null : cast;
    }
}
