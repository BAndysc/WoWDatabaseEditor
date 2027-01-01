using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Test.Extraction;

public class ArrivalDeedsTests
{
    private const uint Sleep = 17743;
    private const int WalkMs = 4000;

    private static SniffEvent Of(long time, SniffEventType type) => new() { Packet = (int)time, TimeMs = time, Type = type, Guid = "a" };

    /// <summary>It goes from place to place, and sleeps at each third one.</summary>
    private static List<SniffEvent> Worker(int rounds, int stayMs = 25_000, int everyMs = 0, uint? emote = null, int afterMs = WalkMs)
    {
        List<SniffEvent> events = [Of(0, SniffEventType.InRange)];
        for (int i = 0; i < rounds * 3; ++i)
        {
            long start = 1000 + i * (WalkMs + stayMs);
            events.Add(new SniffEvent { Packet = (int)start, TimeMs = start, Type = SniffEventType.Move, Guid = "a", DurationMs = WalkMs });
            if (i % 3 == 0)
                events.Add(new SniffEvent { Packet = (int)start + 1, TimeMs = start + afterMs + (everyMs * i % stayMs), Type = emote == null ? SniffEventType.SpellCast : SniffEventType.Emote, Guid = "a", Spell = emote == null ? Sleep : null, Emote = (int?)emote });
        }
        events.Add(Of(1000 + rounds * 3 * (WalkMs + stayMs), SniffEventType.OutOfRange));
        return events;
    }

    private static int CountOf(params List<SniffEvent>[] creatures) => ArrivalDeeds.Find(creatures.Select((events, i) => new ArrivalDeeds.SeenCreature(0, i.ToString(), events))).Count;

    [Test]
    public void WhatComesWithTheArrivalIsNoTimer() => Assert.That(CountOf(Worker(3), Worker(3)), Is.EqualTo(6));

    [Test]
    public void WhoWandersAndGoesToSomebodyHasNoPath()
    {
        Assert.That(CountOf(Visitor(0), Visitor(0)), Is.EqualTo(6));
        Assert.That(CountOf(Visitor(4), Visitor(4)), Is.Zero);

        static List<SniffEvent> Visitor(int randomMoves)
        {
            var events = Worker(3);
            foreach (var cast in events.Where(e => e.Type == SniffEventType.SpellCast))
                cast.Target = "corpse";
            for (int i = 0; i < randomMoves * 3; ++i)
                events.Add(Of(1_000_000 + i, SniffEventType.MoveRandom));
            return events;
        }
    }

    [Test]
    public void ATimerMeetsFewArrivals() => Assert.That(CountOf(Worker(3, everyMs: 3700), Worker(3, everyMs: 3700)), Is.Zero);

    [Test]
    public void OneCreatureIsNotEnough() => Assert.That(CountOf(Worker(6)), Is.Zero);

    [Test]
    public void WhoHardlyStandsDoesAllGesturesAfterAnArrival() => Assert.That(CountOf(Worker(3, 5000, emote: 5), Worker(3, 5000, emote: 5)), Is.Zero);

    [Test]
    public void ACastWouldComeOnTheWayAsWell()
    {
        Assert.That(CountOf(Worker(3, 5000), Worker(3, 5000)), Is.EqualTo(6));
        Assert.That(CountOf(Worker(3, 5000), Worker(3, 5000, afterMs: 1500)), Is.Zero, "it casts on its way");
    }

    [Test]
    public void WhoOnlyTurnsAroundBeforeItsCastArrivesNowhere()
    {
        List<SniffEvent> events = [];
        for (int i = 1; i <= 6; ++i)
        {
            var (turn, cast) = (Of(i * 25_000, SniffEventType.Move), Of(i * 25_000 + 1200, SniffEventType.SpellCast));
            (turn.From, turn.Position, turn.DurationMs, turn.Target, cast.Spell) = ([5, 5, 5], [5, 5, 5], 0, "b", 68844);
            events.AddRange([turn, cast]);
        }
        Assert.That(CountOf(events, events), Is.Zero);
    }
}
