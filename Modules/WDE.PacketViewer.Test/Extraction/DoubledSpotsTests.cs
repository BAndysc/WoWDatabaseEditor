using System.Collections.Generic;
using System.Linq;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class DoubledSpotsTests
{
    private const uint Drinker = 5, Talker = 6, Stranger = 7;

    [TestCase(Drinker, 0f, true, true)]
    [TestCase(Talker, 0f, true, false)]
    [TestCase(Stranger, 0f, false, false, Description = "a rider, or somebody of another scene")]
    [TestCase(Drinker, 1f, false, false, Description = "it stands beside it")]
    public void OnlyOneOfTheSpawnsWasThere(uint other, float yards, bool isDoubled, bool isSameEntry)
    {
        ICreature[] spawns = [Spawn(1, Drinker, 0), Spawn(2, other, yards)];
        var found = Find([Seen(spawns[0], 0, 10)], spawns);
        Assert.That(found?.Spawns.Select(s => s.Guid), isDoubled ? Is.EqualTo(new uint[] { 1, 2 }) : Is.Null);
        Assert.That(found?.IsSameEntry ?? false, Is.EqualTo(isSameEntry));
    }

    [TestCase(20, true, Description = "they take turns")]
    [TestCase(5, false, Description = "both were there")]
    public void TwoAtOnceAreNoDouble(int secondFrom, bool isDoubled)
    {
        ICreature[] spawns = [Spawn(1, Drinker, 0), Spawn(2, Talker, 0)];
        Assert.That(Find([Seen(spawns[0], 0, 10), Seen(spawns[1], secondFrom, secondFrom + 10)], spawns) != null, Is.EqualTo(isDoubled));
    }

    [Test]
    public void WhatAPoolChoosesIsRight()
    {
        ICreature[] spawns = [Spawn(1, Drinker, 0), Spawn(2, Talker, 0)];
        Assert.That(Find([Seen(spawns[0], 0, 10)], spawns, 2), Is.Null);
    }

    private static DoubledSpot? Find(IReadOnlyList<SniffedObject> units, IEnumerable<ICreature> spawns, uint? inPool = null) =>
        DoubledSpots.Find(units, spawns, entry => entry == Stranger ? "Stranger" : "Bar Patron", guid => guid == inPool).SingleOrDefault();

    private static ICreature Spawn(uint guid, uint entry, float x)
    {
        var spawn = Substitute.For<ICreature>();
        spawn.Guid.Returns(guid);
        spawn.Entry.Returns(entry);
        spawn.X.Returns(x);
        return spawn;
    }

    private static SniffedObject Seen(ICreature spawn, int first, int last) => new()
    {
        Guid = new UniversalGuid { Entry = spawn.Entry }, GuidString = $"{spawn.Guid}/{first}", Map = 0, DatabaseCreature = spawn,
        Sightings = { new Sighting(0, new SniffObjectInfo { Entry = spawn.Entry, FirstPacket = first, LastPacket = last, FirstPosition = [spawn.X, 0, 0] }) }
    };
}
