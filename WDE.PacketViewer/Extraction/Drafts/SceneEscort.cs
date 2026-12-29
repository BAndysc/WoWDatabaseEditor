using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>A creature which goes a long way after the player took its quest or selected its gossip.</summary>
/// <param name="Guid">of the creature</param>
/// <param name="Entry">of the creature</param>
/// <param name="StartMs">when the player did it</param>
/// <param name="StartPacket">the packet of it</param>
/// <param name="EndMs">of the last thing which belongs to it</param>
/// <param name="EndPacket">the packet of the last thing</param>
/// <param name="Yards">how far it went, without its fights</param>
public sealed record SceneEscort(string Guid, uint Entry, long StartMs, int StartPacket, long EndMs, int EndPacket, float Yards)
{
    /// <summary>A shorter way is a part of a usual talk.</summary>
    private const float MinYards = 60;
    /// <summary>It does not only walk around its place.</summary>
    private const float MinAwayYards = 40;
    /// <summary>Who walked so far before the player came patrols.</summary>
    private const float MaxYardsBefore = 15;
    private const int BeforeMs = 120000;
    /// <summary>It stands longer: the escort is over.</summary>
    private const int MaxPauseMs = 20000;
    /// <summary>What it does after its last step and its last line.</summary>
    private const int LongestEndingMs = 30000;
    /// <summary>The next move begins that long before the end of the last one and does not interrupt it.</summary>
    private const int EarlyMs = 400;

    private static readonly ConditionalWeakTable<IReadOnlyList<SniffEvent>, IReadOnlyList<SceneEscort>> OfSniffs = new();

    /// <summary>All of a sniff, looked for once.</summary>
    /// <param name="events">of the sniff, in the order of time</param>
    public static IReadOnlyList<SceneEscort> Of(IReadOnlyList<SniffEvent> events) => OfSniffs.GetValue(events, static e => Find(e));

    private static IReadOnlyList<SceneEscort> Find(IReadOnlyList<SniffEvent> events)
    {
        var result = new List<SceneEscort>();
        for (int i = 0; i < events.Count; ++i)
            if (IsStart(events[i]) && Follow(events, i) is { } escort)
            {
                // the quest is accepted right after the gossip: both start the same one
                if (result.FindLastIndex(e => e.Guid == escort.Guid && e.EndMs >= escort.StartMs) is var same and not -1)
                    result[same] = escort;
                else
                    result.Add(escort);
            }
        return result;
    }

    private static bool IsStart(SniffEvent e) => e is { Type: SniffEventType.QuestAccept or SniffEventType.GossipSelect, IsOfCreature: true, Guid: not null };

    /// <summary>What the player does with it when they are there.</summary>
    private static bool IsNextTalk(SniffEvent e) => IsStart(e) || e.Type == SniffEventType.QuestReward;

    /// <returns>null = it does not go far away, or it only goes where the player goes</returns>
    private static SceneEscort? Follow(IReadOnlyList<SniffEvent> events, int start)
    {
        var trigger = events[start];
        var habits = new HashSet<ActorHabit<string>>();
        if (Before(events, start, habits) is not { } home)
            return null;

        var last = trigger;
        var place = home;
        float yards = 0, away = 0;
        int moves = 0, interrupted = 0;
        // until when it is busy for sure
        long busy = trigger.TimeMs, arrives = 0, ending = trigger.TimeMs;
        var fights = false;
        for (int i = start + 1; i < events.Count; ++i)
        {
            var e = events[i];
            if (!fights && e.TimeMs > Math.Min(busy + MaxPauseMs, ending + LongestEndingMs))
                break;
            if (e.Guid != trigger.Guid)
                continue;
            if (e.Type == SniffEventType.Death || IsNextTalk(e) && yards > MinYards)
                break;
            switch (e.Type)
            {
                case SniffEventType.CombatEnter:
                    fights = true;
                    continue;
                case SniffEventType.CombatExit:
                    fights = false;
                    busy = ending = Math.Max(busy, e.TimeMs);
                    continue;
                case SniffEventType.Move when ScenePosition.Of(e.Position) is { } to:
                    if (!fights)
                    {
                        moves++;
                        if (arrives - e.TimeMs > EarlyMs)
                            interrupted++;
                        yards += place.DistanceTo(to);
                        away = Math.Max(away, home.DistanceTo(to));
                        arrives = e.TimeMs + (e.DurationMs ?? 0);
                        (busy, ending) = (Math.Max(busy, arrives), Math.Max(ending, arrives));
                    }
                    place = to;
                    break;
                case SniffEventType.Chat:
                    ending = Math.Max(ending, e.TimeMs);
                    break;
                case SniffEventType.Despawn:
                    return Result(e);
                default:
                    if (!SceneBuilder.IsStep(e) || habits.Contains(ActorHabit.Of(trigger.Guid!, e)))
                        continue;
                    break;
            }
            if (fights)
                continue;
            busy = Math.Max(busy, e.TimeMs);
            last = e;
        }
        return Result(last);

        // who follows the player gets a new way again and again
        SceneEscort? Result(SniffEvent end) => yards < MinYards || away < MinAwayYards || interrupted * 2 > moves ? null
            : new SceneEscort(trigger.Guid!, trigger.Entry ?? 0, trigger.TimeMs, trigger.Packet, end.TimeMs, end.Packet, yards);
    }

    /// <summary>Where it was when the player came to it.</summary>
    /// <param name="events">of the sniff</param>
    /// <param name="start">the position of what the player did</param>
    /// <param name="habits">what it does all the time</param>
    /// <returns>null = not known, or it was on a way already</returns>
    private static ScenePosition? Before(IReadOnlyList<SniffEvent> events, int start, HashSet<ActorHabit<string>> habits)
    {
        var guid = events[start].Guid!;
        ScenePosition? place = null;
        float yards = 0;
        // where it came into sight can be long ago
        for (int i = 0; i < start; ++i)
        {
            var e = events[i];
            if (e.Guid != guid)
                continue;
            if (ActorWay.IsWay(e) && ScenePosition.Of(e.Position) is { } to)
            {
                if (e.Type is SniffEventType.Spawn or SniffEventType.InRange)
                    yards = 0;
                else if (place is { } from && e.InCombat != true && e.TimeMs >= events[start].TimeMs - BeforeMs)
                    yards += from.DistanceTo(to);
                place = to;
            }
            else if (e.TimeMs >= events[start].TimeMs - BeforeMs && SceneBuilder.IsStep(e))
                habits.Add(ActorHabit.Of(guid, e));
        }
        return yards > MaxYardsBefore ? null : place;
    }
}
