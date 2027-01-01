using System;
using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Extraction.Movement;

/// <summary>Finds what the creatures of an entry do each time soon after they come somewhere, e.g. on a round between a pile, a tree and a place to sleep: at each place something else, so
/// it is no habit of all stops (<see cref="StopHabits"/>), and no timer either.</summary>
internal static class ArrivalDeeds
{
    private const int FewestTimes = 5;
    /// <summary>What only one does can be an accident.</summary>
    private const int FewestCreatures = 2;
    /// <summary>In percent: so often it comes soon after the arrival.</summary>
    private const int MostTimes = 80;
    /// <summary>In percent of the time in which they stand, or for casts also walk: with more of it a timer meets the arrivals as well.</summary>
    private const int MostOfStay = 40;
    private const int SoonMs = 3000;
    /// <summary>The packets come a bit too early.</summary>
    private const int EarlyMs = 250;

    /// <param name="Sniff">its index</param>
    /// <param name="Creature">who does it</param>
    /// <param name="Events">all of the creature, in the order of time</param>
    public readonly record struct SeenCreature(int Sniff, string Creature, IReadOnlyList<SniffEvent> Events);

    /// <param name="Step">what it did</param>
    /// <param name="Packet">which tells it</param>
    /// <param name="Creature">who did it</param>
    /// <param name="IsSoon">after its arrival, null = nobody saw it coming</param>
    /// <param name="IsOnAnother">a cast on somebody else</param>
    private readonly record struct Deed(StepKind Step, SniffPacket Packet, string Creature, bool? IsSoon, bool IsOnAnother);

    /// <param name="creatures">of one entry</param>
    /// <returns>the packets of all that</returns>
    public static IReadOnlyList<SniffPacket> Find(IEnumerable<SeenCreature> creatures) => [.. OfArrivals(creatures).SelectMany(same => same).Select(d => d.Packet)];

    /// <param name="sniffs">the events</param>
    /// <param name="onlyEntry">null = all creatures</param>
    /// <returns>the spells of each entry</returns>
    public static IReadOnlyDictionary<uint, IReadOnlySet<uint>> FindSpells(IReadOnlyList<SniffEventCollector> sniffs, uint? onlyEntry)
    {
        var result = new Dictionary<uint, IReadOnlySet<uint>>();
        foreach (var ofEntry in sniffs.SelectMany((sniff, index) => sniff.Objects.Where(o => o.Key.Type != UniversalHighGuid.GameObject && (onlyEntry == null || o.Key.Entry == onlyEntry))
                     .Select(o => (o.Key.Entry, Seen: new SeenCreature(index, o.Value.Guid, [.. sniff.EventsByGuid[o.Value.Guid]])))).GroupBy(c => c.Entry, c => c.Seen))
            if (OfArrivals(ofEntry).Select(same => same.Key).Where(step => step.Kind == SceneStepKind.Cast).Select(step => step.Id).ToHashSet() is { Count: > 0 } spells)
                result[ofEntry.Key] = spells;
        return result;
    }

    private static IEnumerable<IGrouping<StepKind, Deed>> OfArrivals(IEnumerable<SeenCreature> creatures)
    {
        var deeds = new List<Deed>();
        long soon = 0, stay = 0, walk = 0;
        int moves = 0, randomMoves = 0;
        foreach (var (sniff, creature, events) in creatures)
        {
            // when it came, null = nobody saw it, or it still walks
            long? came = null, sets = null;
            foreach (var e in events)
            {
                if (OnlyTurns(e))
                    continue;
                if (e.Type is SniffEventType.Move or SniffEventType.MoveRandom && e.InCombat != true)
                    _ = e.Type == SniffEventType.Move ? ++moves : ++randomMoves;
                if (e.Type == SniffEventType.Move)
                {
                    Leave(e.TimeMs);
                    came = e.DurationMs is { } duration && e.InCombat != true ? e.TimeMs + duration : null;
                    sets = e.TimeMs;
                }
                else if (e.Type is SniffEventType.Spawn or SniffEventType.InRange or SniffEventType.OutOfRange or SniffEventType.Despawn or SniffEventType.Death or SniffEventType.CombatEnter)
                {
                    Leave(e.TimeMs);
                    came = null;
                }
                else if (e.InCombat != true && StepKind.Of(e) is { Kind: not SceneStepKind.Talk } step)
                    deeds.Add(new Deed(step, new SniffPacket(sniff, e.Packet), creature, came is { } arrival ? e.TimeMs - arrival is >= -EarlyMs and <= SoonMs : null, IsOnAnother(e)));
            }

            void Leave(long time)
            {
                if (came is { } arrival && sets is { } start)
                    walk += Math.Max(Math.Min(time, arrival) - start, 0);
                if (time - came is not (> 0 and var stood))
                    return;
                stay += stood;
                soon += Math.Min(stood, SoonMs);
            }
        }
        // (a creature can keep its gestures for its stops, but the timer of a spell meets it on its way as often as there)
        var onlyCasts = stay == 0 || Amounts.IsAtLeast(soon, stay, MostOfStay);
        if (onlyCasts && Amounts.IsAtLeast(soon, stay + walk, MostOfStay))
            return [];
        return deeds.Where(d => !onlyCasts || d.Step.Kind == SceneStepKind.Cast).GroupBy(d => d.Step).Where(same => IsOfArrival(same, randomMoves >= moves));
    }

    /// <summary>Some clients are told about it with a move which goes nowhere.</summary>
    private static bool OnlyTurns(SniffEvent e) => e is { Type: SniffEventType.Move, DurationMs: 0 } && ScenePosition.Of(e.From) is { } from && ScenePosition.Of(e.Position) is { } to && from.DistanceTo(to) < SamePlace;

    /// <summary>In yards.</summary>
    private const float SamePlace = 0.1f;

    private static bool IsOnAnother(SniffEvent e) => e.Type == SniffEventType.SpellCast && (e.Target ?? e.Targets?.FirstOrDefault()) is { } target && target != e.Guid;

    private static bool IsOfArrival(IEnumerable<Deed> same, bool wanders)
    {
        var all = same.Where(d => d.IsSoon != null).ToList();
        // (who wanders around and goes to somebody now and then has no path: a timer sends it there)
        return all.Count >= FewestTimes && !(wanders && Amounts.IsAtLeast(all.Count(d => d.IsOnAnother), all.Count, MostTimes)) && Amounts.IsAtLeast(all.Count(d => d.IsSoon == true), all.Count, MostTimes) && all.Select(d => d.Creature).Distinct().Count() >= FewestCreatures;
    }
}
