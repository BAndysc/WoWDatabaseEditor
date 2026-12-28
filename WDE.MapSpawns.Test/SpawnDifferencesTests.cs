using System;
using System.Collections.Generic;
using System.Linq;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.MapSpawns.Models;
using WDE.MapSpawns.ViewModels;

namespace WDE.MapSpawns.Test;

public class SpawnDifferencesTests
{
    private static readonly SpawnInstance[] None = Array.Empty<SpawnInstance>();

    private static CreatureSpawnInstance Creature(uint guid, float x = 1, float scale = 1, uint emote = 0, uint weapon = 0) =>
        new(new PendingCreatureData { Guid = guid, Entry = 100, X = x }, new AbstractCreatureTemplate { Entry = 100, Name = "Meatpie", Scale = scale })
        {
            Addon = AddonOf(emote), Equipment = weapon == 0 ? null : EquipmentOf(weapon)
        };

    private static IBaseCreatureAddon AddonOf(uint emote)
    {
        var addon = Substitute.For<IBaseCreatureAddon>();
        addon.Emote.Returns(emote);
        return addon;
    }

    private static IBaseEquipmentTemplate EquipmentOf(uint weapon)
    {
        var equipment = Substitute.For<IBaseEquipmentTemplate>();
        equipment.Item1.Returns(weapon);
        return equipment;
    }

    private static GameObjectSpawnInstance GameObject(uint guid, uint display = 1) =>
        new(new PendingGameObjectData { Guid = guid, Entry = 200 }, new AbstractGameObjectTemplate { Entry = 200, DisplayId = display });

    [Test]
    public void TheSameRowsReadAgainAreNoDifference()
    {
        Assert.That(SpawnDifferences.Find(new SpawnInstance[] { Creature(1, weapon: 5), GameObject(1) },
            new SpawnInstance[] { Creature(1, weapon: 5), GameObject(1) }), Is.Empty);
    }

    [Test]
    public void NewAndDeletedSpawnsAreFound()
    {
        var (stays, goes, comes) = (Creature(1), Creature(2), GameObject(2));
        Assert.That(SpawnDifferences.Find(new SpawnInstance[] { stays, goes }, new SpawnInstance[] { Creature(1), comes }),
            Is.EquivalentTo(new[] { new SpawnDifference(null, comes), new SpawnDifference(goes, null) }));
        Assert.That(SpawnDifferences.Find(None, None), Is.Empty);
    }

    private static IEnumerable<TestCaseData> Changes()
    {
        yield return new TestCaseData(Creature(1), Creature(1, x: 2)).SetName("position");
        yield return new TestCaseData(Creature(1), Creature(1, scale: 2)).SetName("template");
        yield return new TestCaseData(Creature(1), Creature(1, emote: 10)).SetName("addon");
        yield return new TestCaseData(Creature(1), Creature(1, weapon: 5)).SetName("weapon given");
        yield return new TestCaseData(Creature(1, weapon: 4), Creature(1, weapon: 5)).SetName("another weapon");
        yield return new TestCaseData(GameObject(1), GameObject(1, display: 2)).SetName("gameobject template");
    }

    [TestCaseSource(nameof(Changes))]
    public void AChangedSpawnIsReplaced(SpawnInstance shown, SpawnInstance fresh)
    {
        Assert.That(SpawnDifferences.Find(new[] { shown }, new[] { fresh }).Single(), Is.EqualTo(new SpawnDifference(shown, fresh)));
    }

    [TestCase("creature", WorldData.Spawns)]
    [TestCase("creature_template_model", WorldData.Spawns)]
    [TestCase("creature_equip_template", WorldData.Spawns)]
    [TestCase("gameobject_addon", WorldData.Spawns)]
    [TestCase("vehicle_accessory", WorldData.Spawns)]
    [TestCase("creature_movement_template", WorldData.Paths)]
    [TestCase("waypoint_data", WorldData.Paths)]
    [TestCase("creature_queststarter", WorldData.QuestRelations)]
    [TestCase("gameobject_involvedrelation", WorldData.QuestRelations)]
    [TestCase("creature_loot_template", WorldData.None)]
    [TestCase("creature_ai_scripts", WorldData.None)]
    [TestCase("npc_vendor", WorldData.None)]
    public void TablesOfTheView(string table, WorldData expected)
    {
        Assert.That(WorldDataChanges.Classify(DatabaseTable.WorldTable(table)), Is.EqualTo(expected));
    }
}
