using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Test.Extraction;

public class MapDifficultiesTests
{
    private const uint Scenario = 12, Heroic = 2, Mythic = 23;

    [TestCase(Scenario, "12", Description = "no spawn is there in it")]
    [TestCase(Heroic, "1,2")]
    [TestCase(Mythic, "2, 23", Description = "most of those which are there in it")]
    public void TheDifficultiesAreTheOnesOfTheMap(uint seen, string expected)
    {
        MapDifficulties.OfSpawn[] others = [.. Enumerable.Repeat(new MapDifficulties.OfSpawn(null, "1,2"), 5), new(null, "2, 23"), new(null, "0")];
        Assert.That(MapDifficulties.Of(new SeenDifficulty(seen, false), false, others).List, Is.EqualTo(expected));
    }

    [TestCase(1u, 1u, 3u, Description = "most are in both")]
    [TestCase(2u, 1u, 4u, Description = "only there")]
    public void OldCoresHaveAMask(uint index, uint inOne, uint expected)
    {
        MapDifficulties.OfSpawn[] others = [new(3, null), new(3, null), new(inOne, null)];
        Assert.That(MapDifficulties.Of(new SeenDifficulty(index, true), true, others).Mask, Is.EqualTo(expected));
    }

    [TestCase(1u, true, 4u)]
    [TestCase(1u, false, 2u)]
    public void TheIndexOfOldClientsHasAnId(uint index, bool isRaid, uint id) => Assert.That(new SeenDifficulty(index, true).IdOn(isRaid), Is.EqualTo(id));
}
