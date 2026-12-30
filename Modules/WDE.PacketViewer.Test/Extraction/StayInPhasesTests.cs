using System.Collections.Generic;
using NUnit.Framework;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Test.Extraction;

public class StayInPhasesTests
{
    private static SniffEvent At(long time, SniffEventType type) => new() { TimeMs = time, Type = type };

    private static SniffEvent Shift(long time, uint added, uint removed) => new() { TimeMs = time, Type = SniffEventType.PhaseShift, Phases = [added], PhasesAdded = [added], PhasesRemoved = [removed] };

    private static readonly List<SniffEvent> Shifts = [Shift(10_000, 380, 379), Shift(60_000, 381, 380), Shift(120_000, 382, 381), Shift(180_000, 383, 382)];

    [TestCase(10_200, 180_400, new uint[] { 380, 381, 382 })]
    [TestCase(130_000, 180_400, null, Description = "it was not there in the phases before")]
    [TestCase(118_000, 180_400, null, Description = "it was not seen long enough before: the shift can have come late")]
    [TestCase(10_200, 170_000, null, Description = "it went out of sight for another reason: everybody can see it")]
    public void WhatStaysInSightIsInEachPhase(long from, long until, uint[]? expected)
    {
        var stay = new StayInPhases(382, shift => shift.Phases!);
        stay.Add([At(from, SniffEventType.InRange), At(until, SniffEventType.OutOfRange)], Shifts);
        Assert.That(stay.All, Is.EqualTo(expected));
    }

    [Test]
    public void ThePhasesOfTheTimeInBetweenAreNotKnown()
    {
        var stay = new StayInPhases(382, shift => shift.Phases!);
        stay.Add([At(10_200, SniffEventType.InRange), At(50_000, SniffEventType.OutOfRange), At(130_000, SniffEventType.InRange), At(180_400, SniffEventType.OutOfRange)], Shifts);
        Assert.That(stay.All, Is.EqualTo(new uint[] { 380, 382 }));
    }
}
