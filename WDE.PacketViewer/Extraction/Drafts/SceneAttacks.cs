using System;
using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>Actors which attack the player when they are done with their part, or another creature as the answer to the player. How the fight goes on tells who begins it.</summary>
/// <param name="events">of the sniff</param>
/// <param name="melee">of the sniff</param>
/// <param name="objects">all objects of the sniff by the guid</param>
public sealed class SceneAttacks(IReadOnlyList<SniffEvent> events, MeleeLog melee, IReadOnlyDictionary<string, SniffObjectInfo> objects)
{
    /// <summary>After a longer pause the attack is no part of the scene. (a creature on its way to a player who runs away begins to fight much later)</summary>
    private const int MaxPauseMs = 8000, MaxChaseMs = 20000;
    /// <summary>A fight which begins so soon after a spell of the player begins because of it.</summary>
    private const int OpenedBySpellMs = 3000;
    /// <summary>The packets of one moment.</summary>
    private const int SameHitMs = 100;
    /// <summary>The server answers a hit with its next update.</summary>
    private const int AnswerMs = 300;
    /// <summary>It hits its enemy, or casts something on it, so soon after the fight began.</summary>
    private const int FirstHitMs = 10000;
    /// <summary>What the player did to it is answered so soon.</summary>
    private const int AnswerToPlayerMs = 500;

    /// <summary>The moves to the player are replaced by the attack: the server makes them.</summary>
    /// <param name="steps">of the scene, sorted by time</param>
    /// <param name="actors">the guids</param>
    /// <param name="startMs">when the scene starts in the sniff</param>
    /// <param name="toPacket">the last packet of the scene: the attack can come right after it</param>
    public void Add(List<SceneStep> steps, IEnumerable<string> actors, long startMs, int toPacket)
    {
        foreach (var actor in actors.Distinct())
            if (Find(steps, actor, startMs, toPacket) is { } attack)
            {
                steps.RemoveAll(s => s.Actor == actor && s is { Kind: SceneStepKind.Move, TargetsPlayer: true } && s.Time >= attack.Time);
                var after = steps.FindIndex(s => s.Time > attack.Time);
                steps.Insert(after == -1 ? steps.Count : after, attack);
            }
    }

    private SceneStep? Find(List<SceneStep> steps, string actor, long startMs, int toPacket)
    {
        if ((FindAnswer(actor, startMs) ?? FindAttackOnCreature(actor, startMs)) is { } answer)
            return answer;
        if (FirstFightOf(actor, startMs) is not { Entry: { } entry } fight || HasPlayerBegun(actor, fight.TimeMs))
            return null;
        var last = steps.FindLast(s => s.Actor == actor && s is not { Kind: SceneStepKind.Move, TargetsPlayer: true } && s.Time + startMs < fight.TimeMs)
            ?? steps.Find(s => s.SummonedActor == actor);
        if (last == null)
            return null;
        var chase = ChaseOf(actor, last.Time + startMs, fight.TimeMs);
        if (chase == null && !IsOnPlayer(actor, fight.TimeMs))
            return null;
        var begins = chase ?? fight;
        if (begins.TimeMs - startMs - last.Time > MaxPauseMs || begins.Packet > toPacket && HasPlayerActed(actor, toPacket, begins.Packet))
            return null;
        return new SceneStep { Kind = SceneStepKind.Attack, Entry = entry, Actor = actor, Time = begins.TimeMs - startMs, Packet = begins.Packet, TargetsPlayer = true };
    }

    /// <summary>It attacks at once when the spell of the player hits it. Others of its entry don't, so the spell alone does not begin the fight.</summary>
    private SceneStep? FindAnswer(string actor, long startMs)
    {
        for (int i = events.FirstAt(startMs - SceneBuilder.SameMomentMs); i < events.Count && events[i].TimeMs <= startMs + SceneBuilder.SameMomentMs; ++i)
            if (events[i] is { Type: SniffEventType.CombatEnter, Entry: { } entry } fight && fight.Guid == actor && SpellBefore(actor, fight.TimeMs) is { } spell
                && HitOutcomes.Of(events, objects, entry, spell).IsChoice)
                return new SceneStep { Kind = SceneStepKind.Attack, Entry = entry, Actor = actor, Time = Math.Max(0, fight.TimeMs - startMs), Packet = fight.Packet, TargetsPlayer = true };
        return null;
    }

    /// <summary>The player clicks it, talks to it or casts something on it, and it attacks another creature at once.</summary>
    private SceneStep? FindAttackOnCreature(string actor, long startMs)
    {
        for (int i = events.FirstAt(startMs - SceneBuilder.SameMomentMs); i < events.Count && events[i].TimeMs <= startMs + AnswerToPlayerMs; ++i)
            if (events[i] is { Type: SniffEventType.CombatEnter, Entry: { } entry } fight && fight.Guid == actor && IsAskedByPlayer(actor, fight.TimeMs)
                && melee.FirstAttackerOf(actor, fight.TimeMs - OpenedBySpellMs, fight.TimeMs) == null
                && VictimOf(actor, fight.TimeMs) is { } victim && objects.TryGetValue(victim, out var info) && info is { IsCreature: true, SummonedByPlayer: false } && info.Entry != entry)
                return new SceneStep { Kind = SceneStepKind.Attack, Entry = entry, Actor = actor, Time = Math.Max(0, fight.TimeMs - startMs), Packet = fight.Packet, TargetEntry = info.Entry };
        return null;
    }

    private bool IsAskedByPlayer(string actor, long fightMs)
    {
        for (int i = events.FirstAt(fightMs - AnswerToPlayerMs); i < events.Count && events[i].TimeMs <= fightMs; ++i)
            if (events[i] is var e && (SceneTrigger.IsSpellOfPlayer(e) ? e.IsOn(actor) : e.Guid == actor && SceneTrigger.Of(e) is { Kind: SceneTriggerKind.SpellClick or SceneTriggerKind.GossipSelect or SceneTriggerKind.QuestAccept or SceneTriggerKind.QuestReward }))
                return true;
        return false;
    }

    /// <returns>the spell of a player which hits it right before the fight, null = none</returns>
    private uint? SpellBefore(string actor, long fightMs)
    {
        for (int i = events.FirstAt(fightMs + SameHitMs + 1) - 1; i >= 0 && events[i].TimeMs >= fightMs - AnswerMs; --i)
            if (SceneTrigger.IsSpellOfPlayer(events[i]) && events[i].IsOn(actor))
                return events[i].Spell;
        return null;
    }

    /// <returns>null = it never fights after the start, or it does already</returns>
    private SniffEvent? FirstFightOf(string actor, long startMs)
    {
        var isFighting = false;
        foreach (var e in events)
            if (e.Guid != actor)
                continue;
            else if (e.Type == SniffEventType.CombatExit)
                isFighting = false;
            else if (e.Type == SniffEventType.CombatEnter && e.TimeMs <= startMs + SceneBuilder.SameMomentMs)
                isFighting = true;
            else if (e.Type == SniffEventType.CombatEnter)
                return isFighting ? null : e;
        return null;
    }

    /// <returns>its first move to the player before the fight, null = it did not move, or somewhere else</returns>
    private SniffEvent? ChaseOf(string actor, long fromMs, long fightMs)
    {
        SniffEvent? first = null;
        for (int i = events.FirstAt(Math.Max(fromMs, fightMs - MaxChaseMs)); i < events.Count && events[i].TimeMs <= fightMs; ++i)
            if (events[i] is { Type: SniffEventType.Move } move && move.Guid == actor)
                first = IsPlayer(move.Target) ? first ?? move : null;
        return first;
    }

    private bool HasPlayerBegun(string actor, long fightMs)
    {
        for (int i = events.FirstAt(fightMs - OpenedBySpellMs); i < events.Count && events[i].TimeMs <= fightMs + SameHitMs; ++i)
            if (SceneTrigger.IsSpellOfPlayer(events[i]) && events[i].IsOn(actor))
                return true;
        return IsPlayer(melee.FirstAttackerOf(actor, fightMs - OpenedBySpellMs, fightMs + SameHitMs));
    }

    /// <summary>Its first victim, or the first one on whom it casts something.</summary>
    private bool IsOnPlayer(string actor, long fightMs) => IsPlayer(VictimOf(actor, fightMs));

    private string? VictimOf(string actor, long fightMs)
    {
        if (melee.FirstVictimOf(actor, fightMs - SameHitMs, fightMs + FirstHitMs) is { } victim)
            return victim;
        for (int i = events.FirstAt(fightMs - SameHitMs); i < events.Count && events[i].TimeMs <= fightMs + FirstHitMs; ++i)
            if (events[i] is { Type: SniffEventType.SpellCast or SniffEventType.SpellCastStart, Target: { } target } cast && cast.Guid == actor && target != actor)
                return target;
        return null;
    }

    /// <summary>Then that makes it attack, and not the scene.</summary>
    private bool HasPlayerActed(string actor, int afterPacket, int beforePacket)
    {
        HashSet<string> only = [actor];
        return events.Any(e => e.Packet > afterPacket && e.Packet < beforePacket && SceneNotes.DescribeOfPlayer(e, only) != null);
    }

    private bool IsPlayer(string? guid) => guid != null && objects.TryGetValue(guid, out var info) && info.ObjectType == UniversalHighGuid.Player;
}
