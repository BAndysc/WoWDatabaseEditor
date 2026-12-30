using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Test.Extraction;

public class VehicleRidersTests
{
    [Test]
    public void MostOftenSeenRiderOfEachSeat()
    {
        var places = VehicleRiders.Find([new("A", 1, 5), new("A", 1, 5), new("A", 0, 6), new("B", 1, 7), new("C", 1, 7)]);
        Assert.That(places.Select(p => (p.Seat, p.Rider, p.Seen)), Is.EqualTo(new[] { (0, 6u, 1), (1, 7u, 2) }));
        Assert.That(places[1].Others, Is.EqualTo(new[] { 5u }));
    }
}

public class SpellClicksTests
{
    private static SniffEvent Click(long time, string on = "C") => new() { TimeMs = time, Type = SniffEventType.PlayerSpellClick, Guid = on, Entry = 5 };

    private static SniffEvent Cast(long time, string caster, uint spell, string? target = null) =>
        new() { TimeMs = time, Type = SniffEventType.SpellCast, Guid = caster, Spell = spell, Target = target };

    private static (uint? Spell, NpcSpellClickFlags Flags, bool BetweenBoth) FindOne(params SniffEvent[] events)
    {
        var click = SpellClicks.Find(events, "P").Single();
        return (click.Spell, click.Flags, click.BetweenBoth);
    }

    [TestCase(15000, true)]
    [TestCase(60000, false, Description = "something else took it away")]
    public void WhoIsGoneAfterEachClickIsUsedUp(int goneMs, bool isUsed)
    {
        List<ClickAftermath.Clicked> clicks = [.. Enumerable.Range(1, 3).Select(i => new ClickAftermath.Clicked(
            [new SniffEvent { Packet = i, TimeMs = i, Type = SniffEventType.PlayerSpellClick }, new SniffEvent { Packet = 100, TimeMs = i + goneMs, Type = SniffEventType.Despawn }], i))];
        Assert.That(ClickAftermath.Find(clicks)?.Gone?.Min, isUsed ? Is.EqualTo(goneMs) : Is.Null);
        Assert.That(ClickAftermath.Find(clicks[..1]), Is.Null, "one can be chance");
    }

    [Test]
    public void SpellBetweenBothIsTheOne()
    {
        Assert.That(FindOne(Click(0), Cast(10, "X", 1, "C"), Cast(20, "P", 2), Cast(30, "P", 3, "C")), Is.EqualTo(((uint?)3, NpcSpellClickFlags.CasterClicker, true)));
        Assert.That(FindOne(Click(0), Cast(20, "C", 2, "P")), Is.EqualTo(((uint?)2, NpcSpellClickFlags.TargetClicker, true)));
    }

    [Test]
    public void TheCreatureAnswersTheSpellOfTheClick() =>
        Assert.That(FindOne(Click(0), Cast(20, "P", 2), Cast(20, "C", 3, "P")), Is.EqualTo(((uint?)2, NpcSpellClickFlags.CasterClicker, false)));

    /// <summary>The quest puts the player on the vehicle, and after that the click does.</summary>
    [TestCase(SniffEventType.QuestAccept, 2u)]
    [TestCase(SniffEventType.Chat, null, Description = "the player casts it alone")]
    public void AQuestCanCastTheSameSpell(SniffEventType before, uint? spell) =>
        Assert.That(FindOne(new SniffEvent { TimeMs = 0, Type = before }, Cast(100, "P", 2), Click(9000), Cast(9100, "P", 2)).Spell, Is.EqualTo(spell));

    [Test]
    public void SpellWithoutTarget()
    {
        Assert.That(FindOne(Click(0), Cast(20, "P", 2)), Is.EqualTo(((uint?)2, NpcSpellClickFlags.CasterClicker, false)));
        Assert.That(FindOne(Click(0), Cast(20, "P", 2, "X"), Cast(1600, "P", 3)), Is.EqualTo(((uint?)null, default(NpcSpellClickFlags), false)));
    }

    [Test]
    public void WhatThePlayerAlsoCastsAloneIsNotOfTheClick()
    {
        Assert.That(FindOne(Cast(0, "P", 7, "X"), Click(5000), Cast(5010, "P", 7, "C"), Cast(5020, "P", 8, "C")).Spell, Is.EqualTo(8));
    }

    [Test]
    public void RideWithoutItsSpell()
    {
        var ride = new SniffEvent { TimeMs = 100, Type = SniffEventType.VehicleEnter, Guid = "P", Target = "C" };
        Assert.That(FindOne(Click(0), ride), Is.EqualTo(((uint?)SpellClicks.RideVehicle, NpcSpellClickFlags.CasterClicker, true)));
    }

    [Test]
    public void EachClickHasItsOwnSpell()
    {
        var events = new List<SniffEvent> { Click(0), Click(100, "D"), Cast(200, "P", 2, "C"), Cast(210, "P", 3, "D") };
        Assert.That(SpellClicks.Find(events, "P").Select(c => c.Spell), Is.EqualTo(new uint?[] { null, 3 }));
        Assert.That(SpellClicks.Find(events, null), Is.Empty);
    }
}
