using System.Collections.Generic;
using NUnit.Framework;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class ReplacementsTests
{
    private const uint Prideling = 47481;

    [TestCase(400, 30, 8)]
    [TestCase(400, 0, null, Description = "it comes back at the same place")]
    [TestCase(5000, 30, null, Description = "each has a respawn time of its own")]
    public void AnotherOneAppearsElsewhereWhenOneIsGone(int pauseMs, float yards, int? times)
    {
        var events = new List<SniffEvent> { Event(0, SniffEventType.InRange, "0", 0) };
        for (int i = 0; i < 8; ++i)
        {
            events.Add(Event(i * 10_000 + 10_000, SniffEventType.Despawn, $"{i}", null));
            events.Add(Event(i * 10_000 + 10_000 + pauseMs, SniffEventType.Spawn, $"{i + 1}", (i + 1) * yards));
        }
        var found = new Replacements([events]);
        Assert.That(found.Of(Prideling, false)?.Times, Is.EqualTo(times));
        Assert.That(found.Of(Prideling, true), Is.Null);
    }

    private static SniffEvent Event(long time, SniffEventType type, string guid, float? x) => new()
    {
        TimeMs = time, Type = type, Guid = guid, Entry = Prideling, ObjectType = UniversalHighGuid.Creature, Position = x is { } at ? [at, 0, 0] : null
    };
}
