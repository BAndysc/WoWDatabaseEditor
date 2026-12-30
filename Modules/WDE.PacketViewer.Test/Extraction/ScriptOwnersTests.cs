using System.Collections.Generic;
using System.Numerics;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Test.Extraction;

public class ScriptOwnersTests
{
    private static SniffedObject Unit(string guid, float x, uint? spawn)
    {
        var unit = new SniffedObject { Guid = default, GuidString = guid, Map = 0, Sightings = { new Sighting(0, new SniffObjectInfo { FirstPosition = [x, 0, 0] }) } };
        if (spawn is { } known)
        {
            var creature = Substitute.For<ICreature>();
            creature.Guid.Returns(known);
            unit.DatabaseCreature = creature;
        }
        return unit;
    }

    [Test]
    public void OnlyTheOnesWhichDidItAreNamed()
    {
        var owners = ScriptOwners.Of([Unit("spawn", 1, 100), Unit("new", 2, null), Unit("idle", 3, 101), Unit("idle new", 4, null)], new HashSet<string> { "spawn", "new" });
        Assert.That(owners.Spawns, Is.EqualTo(new[] { 100u }));
        Assert.That(owners.Homeless, Is.EqualTo(new[] { new Vector3(2, 0, 0) }));
    }

    [TestCase(true, false, "guid 100")]
    [TestCase(false, true, "No spawn of the database did it")]
    [TestCase(true, true, "New ones did it as well")]
    [TestCase(false, false, "")]
    public void ItIsToldWhoGetsTheScript(bool hasSpawn, bool hasNew, string expected) =>
        Assert.That(new ScriptOwners(hasSpawn ? [100] : [], hasNew ? [new Vector3(2, 0, 0)] : []).Describe(), expected.Length > 0 ? Does.Contain(expected) : Is.Empty);
}
