using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Extraction.Phases;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Test.Extraction;

public class SeenPlayerAuraTests
{
    private const uint Spell = 84891;
    private const int OldZone = 28, Zone = 139, Area = 2619;

    private static SniffEvent Of(long time, SniffEventType type, uint? quest = null) =>
        new() { Packet = (int)time, TimeMs = time, Type = type, Guid = "p", Spell = quest == null ? Spell : null, Quest = quest };
    private static SniffEvent Gets(long time) => Of(time, SniffEventType.AuraApplied);
    private static SniffEvent Loses(long time) => Of(time, SniffEventType.AuraRemoved);
    /// <summary>The first auras of a sniff are the ones which the player had already.</summary>
    private static SniffEvent Other => new() { Packet = 1, TimeMs = 1, Type = SniffEventType.AuraApplied, Guid = "p", Spell = 1 };

    private static AreaChange At(long time, int zone, int area) => new((int)time, time, 0, zone, area);

    private static SeenPlayerAura Read(IReadOnlyList<SniffEvent> events, params AreaChange[] places)
    {
        var auras = new Dictionary<uint, SeenPlayerAura>();
        SeenPlayerAura.Read(events, places, "p", spell => spell == Spell, auras);
        return auras.Values.Single();
    }

    [Test]
    public void ThePlaceIsTheOneWhichIsToldRightAfterTheAura()
    {
        var aura = Read([Other, Gets(9000), Loses(20000)], At(100, OldZone, 5), At(9100, Zone, Area), At(20100, Zone, 0));
        Assert.That(aura.Zone, Is.EqualTo(Zone));
        Assert.That(aura.Areas, Is.EqualTo(new[] { Area }));
    }

    [Test]
    public void TheSpellOfAnItemIsOfNoPlace()
    {
        var auras = new Dictionary<uint, SeenPlayerAura>();
        SeenPlayerAura.Read([Other, Of(8900, SniffEventType.PlayerUseItem), Gets(9000), Loses(20000)], [At(9100, Zone, Area)], "p", spell => spell == Spell, auras);
        Assert.That(auras, Is.Empty);
    }

    [TestCase(Zone, 100)]
    [TestCase(OldZone, 0)]
    public void WhoWasInTheZoneBeforeWithoutItDisprovesTheZone(int before, int missedAt) =>
        Assert.That(Read([Other, Gets(9000), Loses(20000)], At(100, before, 5), At(8900, Zone, Area)).MissedAtPacket, Is.EqualTo(missedAt));

    /// <summary>The auras of the login come in several packets.</summary>
    [Test]
    public void WhatThePlayerHasAtTheLoginWasThereBefore() =>
        Assert.That(Read([Other, Gets(500), Loses(20000)], At(0, Zone, 5), At(8900, Zone, Area)).MissedAtPacket, Is.Zero);

    [Test]
    public void AnAreaWhereItStaysHasItToo()
    {
        var aura = Read([Other, Gets(9000), Loses(30000)], At(9100, Zone, Area), At(20000, Zone, 2620), At(30100, Zone, 0));
        Assert.That(aura.Areas, Is.EqualTo(new[] { Area, 2620 }));
    }

    [TestCase(OldZone, true)]
    [TestCase(Zone, false)]
    public void WhatThePlayerGetsInEachZoneIsNotOfTheZone(int next, bool isOfPlayer) =>
        Assert.That(Read([Other, Gets(9000), Loses(20000), Gets(30000)], At(9100, Zone, Area), At(30100, next, 5)).IsOfPlayer, Is.EqualTo(isOfPlayer));

    [TestCase(8500, true)]
    [TestCase(3000, false)]
    public void AfterARideTheZoneIsNotTheReason(long exit, bool isOfRide) =>
        Assert.That(Read([Other, Of(exit, SniffEventType.VehicleExit), Gets(9000), Loses(20000)], At(100, Zone, Area)).ComesAfterRide, Is.EqualTo(isOfRide));

    /// <summary>Another aura of the player is there from 1 s to 9 s.</summary>
    [TestCase(8000u, 99)]
    // (somebody took it away before its time)
    [TestCase(20000u, 0)]
    public void WhatComesWhenTheTimeOfAnotherAuraIsOverIsOfAChain(uint duration, int chained)
    {
        SniffEvent before = new() { Packet = 1000, TimeMs = 1000, Type = SniffEventType.AuraApplied, Guid = "p", Spell = 99, DurationMs = duration };
        SniffEvent end = new() { Packet = 9000, TimeMs = 9000, Type = SniffEventType.AuraRemoved, Guid = "p", Spell = 99 };
        Assert.That(Read([Other, before, end, Gets(9000), Loses(20000)], At(100, Zone, Area)).ComesAfterAura, Is.EqualTo(chained));
    }

    [Test]
    public void LeavingTheZoneSaysNothingOfTheArea() => Assert.That(Read([Other, Gets(9000), Loses(20000)], At(9100, Zone, Area), At(20100, OldZone, 5)).Areas, Is.Empty);

    [Test]
    public void AQuestWhichEndsItSaysNothingOfTheArea()
    {
        var aura = Read([Other, Gets(9000), Of(20000, SniffEventType.QuestReward, 77), Loses(20010)], At(9100, Zone, Area), At(20100, Zone, 0));
        Assert.That(aura.Areas, Is.Empty);
        Assert.That(aura.End, Is.EqualTo(77));
    }

    /// <summary>At 9 s the quest is accepted.</summary>
    [TestCase(false)]
    [TestCase(true, Description = "the spell of the quest gives it only once")]
    public void AnAuraWhichComesBackWithTheAreaIsOfTheArea(bool comesBack)
    {
        SniffEvent[] events = [Other, Of(9000, SniffEventType.QuestAccept, 77), Gets(9010), Loses(20000)];
        var aura = Read(comesBack ? [.. events, Gets(30000)] : events, At(100, Zone, Area), At(20100, Zone, 5), At(30100, Zone, Area));
        Assert.That((aura.Start, aura.ComesWithArea), Is.EqualTo((77u, comesBack)));
    }

    [Test]
    public void ARenewalWithAQuestIsNoEnd()
    {
        var aura = Read([Other, Gets(9000), Of(20000, SniffEventType.QuestReward, 77), Loses(20010), Gets(20012)], At(9100, Zone, Area));
        Assert.That((aura.Start, aura.End, aura.Applied, aura.Removed), Is.EqualTo((0u, 0u, 1, 0)));
    }

    [TestCase(Zone, 0u)]
    [TestCase(OldZone, 77u, Description = "somewhere else it can depend on something else")]
    public void WhatComesBackLaterWasNotEndedByTheQuest(int zone, uint end)
    {
        var aura = Read([Other, Gets(9000), Of(20000, SniffEventType.QuestReward, 77), Loses(20010), Gets(60000)], At(9100, Zone, Area), At(60100, zone, 1));
        Assert.That(aura.End, Is.EqualTo(end));
    }

    [Test]
    public void AQuestDoesNotGiveWhatWasThereBefore()
    {
        var aura = Read([Other, Gets(9000), Loses(20000), Of(30000, SniffEventType.QuestAccept, 77), Gets(30010)], At(9100, Zone, Area), At(20100, OldZone, 0), At(25000, Zone, Area));
        Assert.That(aura.Start, Is.Zero);
    }

    [TestCase(Zone, 60000)]
    [TestCase(OldZone, 0)]
    public void ComingBackWithoutGettingItIsNoticed(int zone, int missedAt)
    {
        var aura = Read([Gets(500), Loses(9000)], At(600, Zone, Area), At(9100, 1, 2), At(60000, zone, 7));
        Assert.That(aura.Applied, Is.Zero);
        Assert.That(aura.MissedAtPacket, Is.EqualTo(missedAt));
    }

    [TestCase(9000, 20000, 77u)]
    [TestCase(1000, 20000, 0u, Description = "the player had it before the quest")]
    [TestCase(9000, 40000, 0u, Description = "it went long before the objectives were done")]
    public void AnAuraCanLastUntilTheObjectivesAreDone(long comes, long done, uint quest)
    {
        var aura = Read([Other, .. new[] { Of(5000, SniffEventType.QuestAccept, 77), Gets(comes), Loses(comes + 1000), Gets(comes + 5000), Loses(20050), Of(done, SniffEventType.QuestObjectivesComplete, 77) }.OrderBy(e => e.TimeMs)],
            At(100, Zone, Area));
        Assert.That(aura.WhileInProgress, Is.EqualTo(quest));
        Assert.That(aura.MaybeNeeded, Is.EqualTo(comes > 5000 && quest == 0 ? new uint[] { 77 } : []));
    }

    [Test]
    public void WhatComesBackAfterTheObjectivesDoesNotDependOnThem()
    {
        var aura = Read([Other, Of(5000, SniffEventType.QuestAccept, 77), Gets(9000), Of(20000, SniffEventType.QuestObjectivesComplete, 77), Loses(20050), Gets(60000)], At(100, Zone, Area));
        Assert.That(aura.WhileInProgress, Is.Zero);
    }
}
