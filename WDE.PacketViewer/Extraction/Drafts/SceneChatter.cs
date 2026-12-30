using System;
using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>Finds who talks to itself or casts the same all day long and only stood next to a scene: it does it at other times, too, when nobody else does what is done in the scene.</summary>
public static class SceneChatter
{
    /// <summary>Another play of the scene has the other steps so close to it.</summary>
    private const int SamePlayMs = 60_000;

    /// <summary>A few casts at other times can belong to plays which the player did not see from their beginning.</summary>
    private const int ManyCasts = 5;

    /// <summary>A pose or a weapon which it changes all the time, in the scene and at any other time: no step of any scene.</summary>
    private const int ManyInScene = 3, ManyOutside = 10;

    /// <param name="steps">of the scene, without the chatter afterwards</param>
    /// <param name="events">of the sniff</param>
    /// <param name="mainActor">its lines are the scene</param>
    /// <param name="fromPacket">of the scene</param>
    /// <param name="toPacket">of the scene</param>
    public static IReadOnlyList<LeftOutSteps> Remove(List<SceneStep> steps, IReadOnlyList<SniffEvent> events, string mainActor, int fromPacket, int toPacket)
    {
        var constant = RemoveConstant(steps, events, fromPacket, toPacket);
        var suspects = steps.Where(s => s.Actor != null && s.Actor != mainActor
            // (what it casts right after its spawn it casts at each one)
            && (s.Kind == SceneStepKind.Talk || s is { Kind: SceneStepKind.Cast, AppearedAt: not > 0 })).ToList();
        if (suspects.Count == 0)
            return constant;
        var outside = events.Where(e => e is { Type: SniffEventType.Chat or SniffEventType.Emote or SniffEventType.SpellCast, Entry: not null } && (e.Packet < fromPacket || e.Packet > toPacket)).ToList();
        // (all before anything is removed: the steps tell about each other)
        var chatter = suspects.Where(s => IsHabit(s, 1)).ToHashSet();
        var casts = suspects.Where(s => IsHabit(s, ManyCasts)).ToHashSet();
        var ownChats = new OwnChats(events);
        var chats = steps.Find(s => s.Actor == mainActor) is not { Entry: var main } ? [] : suspects.Where(s => s is { Kind: SceneStepKind.Talk, TargetsPlayer: false } && s.Entry != main && s.TargetEntry != main
            && ownChats.ChatsWithout(s.Entry, [main])).ToHashSet();
        return
        [
            .. constant,
            .. LeftOutSteps.Remove(steps, s => s.Kind == SceneStepKind.Talk && chatter.Contains(s), "it says the same at other times, too, without this scene: a timer of its own does it", "lines"),
            .. LeftOutSteps.Remove(steps, chats.Contains, "it chats all the time, also when nobody of this scene says anything: a timer of its own does it", "lines"),
            .. LeftOutSteps.Remove(steps, s => s.Kind == SceneStepKind.Cast && casts.Contains(s), "it casts the same again and again without this scene: a timer of its own does it", "casts")
        ];

        bool IsHabit(SceneStep step, int times)
        {
            // (others of the entry do the same all the time)
            var others = steps.Where(s => s.Kind is SceneStepKind.Talk or SceneStepKind.Emote or SceneStepKind.Cast && s.Actor != step.Actor && !(s.Entry == step.Entry && s.Id == step.Id)).ToList();
            return others.Count > 0 && outside.Where(e => e.Guid == step.Actor && IsSame(step, e) &&
                                                          !outside.Exists(o => Math.Abs(o.TimeMs - e.TimeMs) <= SamePlayMs && others.Exists(s => s.Entry == o.Entry && IsSame(s, o))))
                .Take(times).Count() == times;
        }
    }

    /// <summary>Also of the main actor.</summary>
    private static IReadOnlyList<LeftOutSteps> RemoveConstant(List<SceneStep> steps, IReadOnlyList<SniffEvent> events, int fromPacket, int toPacket)
    {
        var often = steps.Where(s => s is { Kind: SceneStepKind.Cast, TargetsSelf: true, Actor: not null }).GroupBy(s => (Actor: s.Actor!, Spell: s.Id)).Where(g => g.Count() >= ManyInScene).Select(g => g.Key).ToHashSet();
        if (often.Count == 0)
            return [];
        var outside = events.Where(e => e is { Type: SniffEventType.SpellCast, Guid: not null, Spell: not null } && (e.Packet < fromPacket || e.Packet > toPacket)).CountBy(e => (e.Guid!, e.Spell!.Value)).ToDictionary();
        often.RemoveWhere(cast => outside.GetValueOrDefault(cast) < ManyOutside);
        return LeftOutSteps.Remove(steps, s => s is { Kind: SceneStepKind.Cast or SceneStepKind.RemoveAura, Actor: { } actor } && often.Contains((actor, s.Id)),
            "it casts them on itself all the time, also before and after the scene: no step of it", "casts");
    }

    private static bool IsSame(SceneStep step, SniffEvent e) => step.Kind switch
    {
        SceneStepKind.Talk => e is { Type: SniffEventType.Chat, Text: { } text } && step.Texts.Contains(text),
        SceneStepKind.Emote => e.Type == SniffEventType.Emote && e.Emote == step.Id,
        SceneStepKind.Cast => e.Type == SniffEventType.SpellCast && e.Spell == step.Id,
        _ => false
    };
}
