using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.CoreVersion;
using WDE.Common.Database;
using WDE.Common.Parameters;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.QueryGenerators.Base;
using WDE.QueryGenerators.Models;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class CreatureTemplateExtractorTests
{
    private static readonly AbstractCreatureTemplate Template = new()
    {
        Entry = 5, Name = "Guard", FactionTemplate = 35, SpeedWalk = 1, SpeedRun = 1.14286f, NpcFlags = GameDefines.NpcFlags.Gossip | GameDefines.NpcFlags.Trainer
    };

    private static SniffCreatureLook Look(uint faction = 35, GameDefines.NpcFlags flags = 0, float walk = 1, float run = 1.142857f) =>
        new(faction, (uint)flags, default, walk, run);

    [Test]
    public void SameIsNoChange()
    {
        // (the trainer flag isn't shown to every player, a rounded speed is the same)
        Assert.That(CreatureTemplateExtractor.Compare(Template, new[] { Look(flags: GameDefines.NpcFlags.Gossip) }, true), Is.Null);
        // the sniff does not tell
        Assert.That(CreatureTemplateExtractor.Compare(Template, new[] { Look(0, 0, 0, 0) }, true), Is.Null);
    }

    [Test]
    public void OnlyWhatDiffersIsChanged()
    {
        var update = CreatureTemplateExtractor.Compare(Template, new[] { Look(14, GameDefines.NpcFlags.Vendor, 1.6f), Look(14, GameDefines.NpcFlags.Gossip | GameDefines.NpcFlags.SpellClick, 1.6f) }, true)!.Value;
        Assert.That(update.Faction, Is.EqualTo(14));
        Assert.That(update.AddNpcFlags, Is.EqualTo((uint)GameDefines.NpcFlags.Vendor));
        Assert.That(update.SpeedWalk, Is.EqualTo(1.6f));
        Assert.That(update.SpeedRun, Is.Null);
    }

    [Test]
    public void WhatDiffersBetweenThemIsNotOfTheTemplate()
    {
        Assert.That(CreatureTemplateExtractor.Compare(Template, new[] { Look(14), Look(), Look(14, run: 0.5f), Look(run: 3) }, true), Is.Null);
        // one of many with a spell on it
        Assert.That(CreatureTemplateExtractor.Compare(Template, new[] { Look(), Look(), Look(), Look(run: 3) }, true), Is.Null);
    }

    [TestCase(GameDefines.UnitFlags.ImmuneToPc, GameDefines.UnitFlags.ImmuneToPc | GameDefines.UnitFlags.InCombat, 1, null, null, Description = "the server changes the others")]
    [TestCase((GameDefines.UnitFlags)0, GameDefines.UnitFlags.Uninteractible, 1, GameDefines.UnitFlags.Uninteractible, null)]
    [TestCase(GameDefines.UnitFlags.ImmuneToNpc, (GameDefines.UnitFlags)0, 1, null, null, Description = "a script can take it away from one")]
    [TestCase(GameDefines.UnitFlags.ImmuneToNpc, (GameDefines.UnitFlags)0, 3, null, GameDefines.UnitFlags.ImmuneToNpc)]
    public void UnitFlagsAreOfTheTemplateWhenAllHaveThem(GameDefines.UnitFlags known, GameDefines.UnitFlags seen, int count, GameDefines.UnitFlags? added, GameDefines.UnitFlags? removed)
    {
        var update = CreatureTemplateExtractor.Compare(new AbstractCreatureTemplate { Entry = 5, UnitFlags = known }, [.. Enumerable.Repeat(new SniffCreatureLook(0, 0, default, 0, 0, UnitFlags: seen), count)], true);
        Assert.That((update?.AddUnitFlags, update?.RemoveUnitFlags), Is.EqualTo((added, removed)));
    }

    [TestCase(GameDefines.UnitFlags.ImmuneToPc | GameDefines.UnitFlags.ImmuneToNpc | GameDefines.UnitFlags.Uninteractible, true, "is immune to players and creatures, can't be clicked")]
    [TestCase(GameDefines.UnitFlags.ImmuneToNpc | GameDefines.UnitFlags.Uninteractible, false, "isn't immune to creatures, can be clicked")]
    [TestCase((GameDefines.UnitFlags)0, true, "")]
    public void UnitFlagsAreToldInWords(GameDefines.UnitFlags flags, bool has, string text) =>
        Assert.That(string.Join(", ", CreatureTemplateExtractor.Describe(flags, has)), Is.EqualTo(text));

    [TestCase(0u, 835u, false, true)]
    [TestCase(0u, 835u, true, true, Description = "what a player summons has seats as well")]
    [TestCase(0u, null, false, false)]
    [TestCase(120u, 835u, false, false, Description = "a script can change the seats")]
    public async Task SeatsWhichTheDatabaseLacksAreAdded(uint known, uint? seen, bool isSummon, bool isAdded)
    {
        var info = new SniffObjectInfo { Guid = "wagon", Entry = 5, ObjectType = UniversalHighGuid.Vehicle, VehicleId = seen, Look = Look(), SummonedByPlayer = isSummon };
        var database = Substitute.For<ICachedDatabaseProvider>();
        database.GetCachedCreatureTemplate(5).Returns(new AbstractCreatureTemplate { Entry = 5, Name = "Wagon", FactionTemplate = 35, SpeedWalk = 1, SpeedRun = 1.14286f, VehicleId = known });
        List<SniffedObject> creatures = [new() { Guid = new UniversalGuid { Entry = 5, Type = UniversalHighGuid.Vehicle }, GuidString = "wagon", Map = 1, Sightings = { new Sighting(0, info) } }];
        var context = new SniffExtractionContext
        {
            Sniffs = [SceneDoubtsTests.NewSniff()], Creatures = creatures, GameObjects = [], UnknownEntries = [], CreatureSpawns = new Dictionary<uint, IReadOnlyList<ICreature>>(), GameObjectSpawns = new GameObjectSpawns(), Addons = new CreatureAddons(database, true),
            OtherScripts = CreatureScriptUses.None, Spells = Substitute.For<IDbcSpellService>(), CoreMajorVersion = 0, WanderDistances = new SeenWanderDistances(creatures)
        };
        var core = Substitute.For<ICurrentCoreVersion>();
        List<SniffCandidate> found = [];
        await new CreatureTemplateExtractor(database, Substitute.For<IParameterFactory>(), Substitute.For<IQueryGenerator<CreatureTemplateUpdate>>(), core, []).Extract(context, found, default);
        Assert.That(found.Select(c => c.Title), Is.EqualTo(isAdded ? ["Wagon (5): has the seats of vehicle 835"] : Array.Empty<string>()));
    }

    [Test]
    public void NpcFlagsOfTheFirstClientAreNotCompared()
    {
        Assert.That(CreatureTemplateExtractor.Compare(Template, new[] { Look(flags: GameDefines.NpcFlags.Vendor) }, false), Is.Null);
    }

    [Test]
    public void UsualSpeedsOfANewerClientAreLeftOut()
    {
        var update = CreatureTemplateExtractor.WithoutUsualSpeeds(new CreatureTemplateUpdate { Faction = 14, SpeedWalk = 1, SpeedRun = 1.14286f });
        Assert.That((update.Faction, update.SpeedWalk, update.SpeedRun), Is.EqualTo(((uint?)14, (float?)null, (float?)null)));
        Assert.That(CreatureTemplateExtractor.WithoutUsualSpeeds(new CreatureTemplateUpdate { SpeedRun = 1.42857f }).SpeedRun, Is.EqualTo(1.42857f));
    }

    [Test]
    public void MissingEquipment()
    {
        var sword = new EquipmentItems(1, 0, 0);
        var bow = new EquipmentItems(0, 0, 2);
        var missing = EquipmentPlan.FindMissing(new[] { bow, sword, default, sword, new EquipmentItems(3, 0, 0) }, new[] { new EquipmentItems(3, 0, 0) });
        Assert.That(missing, Is.EqualTo(new HeldItems[] { new(sword, 2), new(bow, 1) }));
    }
}
