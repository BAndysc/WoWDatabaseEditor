using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Test.Extraction;

public class StopHabitsTests
{
    private const uint Submerged = 9;
    private const int WalkMs = 10000, StayMs = 20000;

    private static SniffEvent Of(long time, SniffEventType type) => new() { Packet = (int)time, TimeMs = time, Type = type, Guid = "a" };
    private static SniffEvent State(long time, uint state) => new() { Packet = (int)time, TimeMs = time, Type = SniffEventType.StandState, Guid = "a", Id = state };

    /// <summary>It walks and stands in turn, and submerges for as long as it stands.</summary>
    private static List<SniffEvent> Watcher(int stops, int downAfter = 1600, bool isRegular = true)
    {
        List<SniffEvent> events = [Of(0, SniffEventType.InRange)];
        for (int i = 0; i <= stops; ++i)
        {
            long start = 5000 + i * (WalkMs + StayMs), arrival = start + WalkMs;
            events.Add(new SniffEvent { Packet = (int)start, TimeMs = start, Type = SniffEventType.Move, Guid = "a", DurationMs = WalkMs });
            if (i == stops)
                break;
            events.Add(State(arrival + downAfter + (isRegular ? 0 : i * 1700), Submerged));
            events.Add(State(arrival + StayMs - 1200, 0));
        }
        return events;
    }

    [Test]
    public void WhatAllDoAtEachStopIsAHabit() => Assert.That(StopHabits.Find([Watcher(2), Watcher(2)]), Is.EquivalentTo(new[]
    {
        new StopHabit(new StepKind(SceneStepKind.StandState, Submerged), 1600, false, 4),
        new StopHabit(new StepKind(SceneStepKind.StandState, 0), 1200, true, 4)
    }));

    [Test]
    public void OneCreatureTellsNothingOfTheEntry() => Assert.That(StopHabits.Find([Watcher(6)]), Is.Empty);

    [Test]
    public void ATimerIsNoHabit() => Assert.That(StopHabits.Find([Watcher(4, 200, false), Watcher(4, 200, false)]).Select(h => h.Step.Id), Is.EqualTo(new[] { 0u }));

    [Test]
    public void WhoOnlyComesIntoSightHasNotArrived() =>
        Assert.That(StopHabits.Find(Enumerable.Repeat(new[] { Of(0, SniffEventType.InRange), State(1600, Submerged), Of(30000, SniffEventType.OutOfRange) }, 6)), Is.Empty);
}
