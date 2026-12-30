using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class DepartureTests
{
    private const uint Thief = 45642, Vanish = 51347;

    private static SniffEvent Event(SniffEventType type, long time) => new() { Type = type, TimeMs = time, Packet = (int)time / 100, Guid = "a", Entry = Thief, ObjectType = UniversalHighGuid.Creature };

    private static SniffEvent Walk(long time, float from, float to, uint ms)
    {
        var e = Event(SniffEventType.Move, time);
        (e.From, e.Position, e.DurationMs) = ([from, 0, 0], [to, 0, 0], ms);
        return e;
    }

    [TestCase(11_000, 50, true)]
    [TestCase(30_000, 50, false, Description = "it stood there for a while")]
    [TestCase(11_000, 5, false, Description = "a step to the side")]
    public void WhoIsGoneAtTheEndOfItsWayWasSentAway(int goneAt, float yards, bool isFound)
    {
        var cast = Event(SniffEventType.SpellCast, 10_200);
        cast.Spell = Vanish;
        List<SniffEvent> own = [Event(SniffEventType.Spawn, 1000), Walk(2000, 0, yards, 8000), cast, Event(SniffEventType.Despawn, goneAt)];
        var found = Departure.Find(own);
        Assert.That(found != null, Is.EqualTo(isFound));
        if (found != null)
            Assert.That((found.FromPacket, found.ToPacket, found.IsFromSpawn, found.SpellsAtEnd.Single()), Is.EqualTo((10, 110, true, Vanish)));
    }

    [Test]
    public void WhatItDidLongBeforeIsNoPartOfIt()
    {
        List<SniffEvent> own = [Event(SniffEventType.Spawn, 1000), Walk(2000, 0, 20, 5000), Walk(60_000, 20, 40, 5000), Walk(66_000, 40, 80, 5000), Event(SniffEventType.Despawn, 71_500)];
        var found = Departure.Find(own)!;
        Assert.That((found.FromPacket, found.IsFromSpawn, found.Yards), Is.EqualTo((600, false, 60f)));
    }

    [TestCase(SniffEventType.Death)]
    [TestCase(SniffEventType.CombatEnter)]
    public void WhoDiesOrFightsIsNotSentAway(SniffEventType type) =>
        Assert.That(Departure.Find([Walk(2000, 0, 50, 8000), Event(type, 9000), Event(SniffEventType.Despawn, 10_500)]), Is.Null);
}
