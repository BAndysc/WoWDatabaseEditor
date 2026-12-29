using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class RandomStatesTests
{
    private static SniffedObject Unit(ulong guid, float x) => new()
    {
        Guid = new UniversalGuid { Entry = 35186, Type = UniversalHighGuid.Creature, KindCase = UniversalGuid.KindOneofCase.Guid64, Guid64 = new UniversalGuid64 { Low = guid } },
        GuidString = $"{guid}", Map = 648, Sightings = { new Sighting(0, new SniffObjectInfo { FirstPosition = [x, 0, 0] }) }
    };

    [TestCase("a b", "c a", true, Description = "each time another one")]
    [TestCase("a a", "c c", false, Description = "it is of the spot")]
    [TestCase("a b", "c c", false, Description = "only one changed")]
    [TestCase("a", "b", false, Description = "nobody came back")]
    public void WhatChangesWithEachSpawnIsRandom(string first, string second, bool isRandom)
    {
        var seen = new List<(SniffedObject Unit, string State)>();
        foreach (var (states, x) in new[] { (first, 10f), (second, 50f) })
            seen.AddRange(states.Split(' ').Select(state => (Unit((ulong)seen.Count + (ulong)x + (ulong)state[0], x), state)));
        Assert.That(RandomStates.AreRandom(seen, s => s.Unit, s => s.State), Is.EqualTo(isRandom));
    }
}
