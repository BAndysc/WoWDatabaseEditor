using System.Collections.Generic;
using NUnit.Framework;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class ReplacementsTests
{
    private const uint Prideling = 47481;

    [TestCase(400, 0, 30, 8)]
    [TestCase(400, 0, 0, null, Description = "it comes back at the same place")]
    [TestCase(5000, 100, 30, 8, Description = "always after the same wait")]
    [TestCase(2000, 900, 30, null, Description = "each has a respawn time of its own")]
    public void AnotherOneAppearsElsewhereWhenOneIsGone(int pauseMs, int longerMs, float yards, int? times)
    {
        var events = new List<SniffEvent> { Event(0, SniffEventType.InRange, "0", 0) };
        for (int i = 0; i < 8; ++i)
        {
            events.Add(Event(i * 10_000 + 10_000, SniffEventType.Despawn, $"{i}", null));
            events.Add(Event(i * 10_000 + 10_000 + pauseMs + i * longerMs, SniffEventType.Spawn, $"{i + 1}", (i + 1) * yards));
        }
        var found = new Replacements([events]);
        Assert.That(found.Of(Prideling, false)?.Times, Is.EqualTo(times));
        Assert.That(found.Of(Prideling, true), Is.Null);
    }

    [TestCase(7ul, 0, true)]
    [TestCase(8ul, 0, false, Description = "only close to it")]
    [TestCase(7ul, 40, false)]
    public void ACreatureWithTheNumberOfAnObjectBelongsToIt(ulong number, float yards, bool isAttached)
    {
        var rune = new SniffObjectInfo { Entry = 188695, FirstPosition = [0, 0, 0] };
        var bunny = new SniffedObject { Guid = Numbered(UniversalHighGuid.Creature, number), GuidString = "", Map = 0, Sightings = { new Sighting(0, new SniffObjectInfo { FirstPosition = [yards, 0, 0] }) } };
        Assert.That(new AttachedCreatures([(Numbered(UniversalHighGuid.GameObject, 7), rune)]).ObjectOf(bunny) == rune, Is.EqualTo(isAttached));
    }

    [TestCase(7u, 71422u, true)]
    [TestCase(8u, 71422u, false, Description = "another number")]
    [TestCase(7u, null, false, Description = "both are spawns")]
    public void AnObjectComesWithTheSummonOfItsNumber(uint number, uint? spell, bool isSummoned)
    {
        var bunny = new SniffObjectInfo { Entry = 38227, ObjectType = UniversalHighGuid.Creature, FirstPosition = [0, 0, 0], CreatedBySpell = spell };
        var egg = new SniffedObject { Guid = Numbered(UniversalHighGuid.GameObject, number), GuidString = "", Map = 0, Sightings = { new Sighting(0, new SniffObjectInfo { FirstPosition = [0, 0, 1] }) } };
        Assert.That(new AttachedCreatures([(Numbered(UniversalHighGuid.Creature, 7), bunny)]).SummonWith(egg) == bunny, Is.EqualTo(isSummoned));
    }

    private static UniversalGuid Numbered(UniversalHighGuid type, ulong low)
    {
        var guid = new UniversalGuid { Type = type, KindCase = UniversalGuid.KindOneofCase.Guid128 };
        guid.Guid128.Low = low;
        return guid;
    }

    private static SniffEvent Event(long time, SniffEventType type, string guid, float? x) => new()
    {
        TimeMs = time, Type = type, Guid = guid, Entry = Prideling, ObjectType = UniversalHighGuid.Creature, Position = x is { } at ? [at, 0, 0] : null
    };
}
