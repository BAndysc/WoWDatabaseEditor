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

    [Test]
    public void MostOthersPlayDead()
    {
        SniffedObject[] units = [Unit("a", 1, 100), Unit("b", 2, 101), Unit("dead", 3, 102), Unit("dead too", 4, 103), Unit("runs", 5, 104)];
        foreach (var unit in units)
            unit.First.State = new SniffCreatureState();
        units[2].First.State!.Auras.Add(29266);
        units[3].First.State!.Auras.Add(29266);
        var owners = ScriptOwners.Of(units, new HashSet<string> { "a", "b" });
        Assert.That(owners.AuraOfOthers, Is.EqualTo((29266u, 2, 3)));
        Assert.That(owners.Describe(spell => $"aura {spell}"), Does.Contain("guid 100, 101").And.Contain("2 of the 3 others have the aura aura 29266"));
    }

    [Test]
    public void ASpawnOfAnotherPhaseIsNotAddedAgain()
    {
        var unit = Unit("seen", 1, null);
        unit.SpawnOfOtherPhase = 100;
        var owners = ScriptOwners.Of([unit], new HashSet<string> { "seen" });
        Assert.That(owners.Spawns, Is.EqualTo(new[] { 100u }));
        Assert.That(owners.Homeless, Is.Empty);
    }

    [TestCase(false, 55664u)]
    [TestCase(true, null, Description = "one of the others has it, too")]
    public void TheAuraTellsWhoDoesIt(bool isOnOther, uint? expected)
    {
        SniffedObject[] units = [Unit("drunk", 1, 100), Unit("drunk too", 2, null), Unit("sober", 3, 101), Unit("sober too", 4, 102)];
        for (int i = 0; i < units.Length; ++i)
        {
            var state = new SniffCreatureState();
            if (i < 2 || i == 2 && isOnOther)
                state.Auras.Add(55664);
            units[i].First.State = state;
        }
        Assert.That(ScriptOwners.Of(units, new HashSet<string> { "drunk", "drunk too" }).OnlyAura, Is.EqualTo(expected));
    }

    [Test]
    public void CreaturesWithOtherEmotesAreOtherGroups()
    {
        var sets = EmoteSet.Find(new Dictionary<string, Dictionary<uint, int>>
        {
            ["watcher"] = new() { [1] = 5, [5] = 5, [15] = 5, [20] = 5 }, ["watcher too"] = new() { [1] = 5, [5] = 5, [15] = 5 },
            ["talker"] = new() { [6] = 9, [273] = 8, [1] = 1 }, ["seen for a moment"] = new() { [25] = 1 }
        });
        Assert.That(sets.Count, Is.EqualTo(2));
        Assert.That(sets[0].Units, Is.EquivalentTo(new[] { "watcher", "watcher too" }));
        Assert.That(sets[1].Emotes, Is.EqualTo(new uint[] { 6, 273, 1 }));
    }

    [TestCase(true, false, "guid 100")]
    [TestCase(false, true, "No spawn of the database did it")]
    [TestCase(true, true, "New ones did it as well")]
    [TestCase(false, false, "")]
    public void ItIsToldWhoGetsTheScript(bool hasSpawn, bool hasNew, string expected) =>
        Assert.That(new ScriptOwners(hasSpawn ? [100] : [], hasNew ? [new Vector3(2, 0, 0)] : []).Describe(spell => spell.ToString()), expected.Length > 0 ? Does.Contain(expected) : Is.Empty);
}
