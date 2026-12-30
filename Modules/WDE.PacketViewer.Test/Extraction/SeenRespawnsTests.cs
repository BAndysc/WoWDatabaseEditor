using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class SeenRespawnsTests
{
    [TestCase(new[] { 120.4f, 122, 127, 132, 185, 204 }, 120, 4)]
    [TestCase(new[] { 29.9f }, 30, 1)]
    [TestCase(new[] { 91.2f, 91.5f }, 90, 2)]
    [TestCase(new[] { 78f, 413, 421 }, 410, 2, Description = "one was there for another reason")]
    [TestCase(new[] { 21f, 22, 24, 25, 25, 331, 736 }, 20, 5, Description = "nobody was there to see the late ones")]
    [TestCase(new[] { 7.4f, 8, 9 }, 7, 3)]
    public void TheSoonestOnWhichMostAgreeIsTheTime(float[] seconds, int time, int fitting)
    {
        var found = SeenRespawnTime.Of(seconds.Select(s => new SeenRespawn(s, 1, "a")));
        Assert.That((found?.Time.Min, found?.Fitting), Is.EqualTo((time, fitting)));
    }

    private const uint Entry = 5;

    private static SniffedObject Unit(string guid, float x, uint? summonedBySpell = null) => new()
    {
        Guid = new UniversalGuid { Entry = Entry, Type = UniversalHighGuid.Creature }, GuidString = guid, Map = 0,
        Sightings = { new Sighting(0, new SniffObjectInfo { FirstPosition = [x, 0, 0], CreatedBySpell = summonedBySpell }) }
    };

    [TestCase(0, SniffEventType.Death, SniffEventType.Spawn, null, 60)]
    [TestCase(20, SniffEventType.Death, SniffEventType.Spawn, null, null, Description = "of another spawn")]
    [TestCase(0, SniffEventType.Death, SniffEventType.InRange, null, null, Description = "it can be there for long")]
    [TestCase(0, SniffEventType.Despawn, SniffEventType.Spawn, null, null, Description = "a script sent the first one away")]
    [TestCase(0, SniffEventType.Death, SniffEventType.Spawn, 7u, null, Description = "a spell brings it")]
    public void WhatAppearsAtThePlaceOfADeadOneIsItsRespawn(float x, SniffEventType end, SniffEventType start, uint? spell, int? seconds)
    {
        SniffEvent[] events = [new() { Type = end, Guid = "first", TimeMs = 1000 }, new() { Type = start, Guid = "second", TimeMs = 61_000, Position = [x, 0, 0] }];
        var respawns = new SeenRespawns([events], [Unit("first", 0), Unit("second", x, spell)]);
        Assert.That(respawns.Of(false, Entry, 0)?.Time.Min, Is.EqualTo(seconds));
    }

    [Test]
    public void TimesOfAllKindsTellNothing() => Assert.That(SeenRespawnTime.Of(new[] { 107f, 170, 300, 7995 }.Select(s => new SeenRespawn(s, 1, "a"))), Is.Null);
}
