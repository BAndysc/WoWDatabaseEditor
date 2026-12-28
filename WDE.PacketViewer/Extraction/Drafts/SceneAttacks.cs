using System;
using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>Actors which attack the player when they are done with their part. How the fight goes on tells who begins it.</summary>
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
    /// <summary>It hits its enemy, or casts something on it, so soon after the fight began.</summary>
    private const int FirstHitMs = 10000;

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
        for (int i = SceneTrigger.LowerBound(events, Math.Max(fromMs, fightMs - MaxChaseMs)); i < events.Count && events[i].TimeMs <= fightMs; ++i)
            if (events[i] is { Type: SniffEventType.Move } move && move.Guid == actor)
                first = IsPlayer(move.Target) ? first ?? move : null;
        return first;
    }

    private bool HasPlayerBegun(string actor, long fightMs)
    {
        for (int i = SceneTrigger.LowerBound(events, fightMs - OpenedBySpellMs); i < events.Count && events[i].TimeMs <= fightMs + SameHitMs; ++i)
            if (SceneTrigger.IsSpellOfPlayer(events[i]) && (events[i].Target == actor || events[i].Targets?.Contains(actor) == true))
                return true;
        return IsPlayer(melee.FirstAttackerOf(actor, fightMs - OpenedBySpellMs, fightMs + SameHitMs));
    }

    /// <summary>Its first victim, or the first one on whom it casts something.</summary>
    private bool IsOnPlayer(string actor, long fightMs)
    {
        if (melee.FirstVictimOf(actor, fightMs - SameHitMs, fightMs + FirstHitMs) is { } victim)
            return IsPlayer(victim);
        for (int i = SceneTrigger.LowerBound(events, fightMs - SameHitMs); i < events.Count && events[i].TimeMs <= fightMs + FirstHitMs; ++i)
            if (events[i] is { Type: SniffEventType.SpellCast or SniffEventType.SpellCastStart, Target: { } target } cast && cast.Guid == actor && target != actor)
                return IsPlayer(target);
        return false;
    }

    /// <summary>Then that makes it attack, and not the scene.</summary>
    private bool HasPlayerActed(string actor, int afterPacket, int beforePacket)
    {
        HashSet<string> only = [actor];
        return events.Any(e => e.Packet > afterPacket && e.Packet < beforePacket && SceneNotes.DescribeOfPlayer(e, only) != null);
    }

    private bool IsPlayer(string? guid) => guid != null && objects.TryGetValue(guid, out var info) && info.ObjectType == UniversalHighGuid.Player;
}
