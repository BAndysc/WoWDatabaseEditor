using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using NSubstitute;
using NUnit.Framework;
using Prism.Events;
using WDE.Common.Database;
using WDE.Common.Parameters;
using WDE.Common.Tasks;
using WDE.MapSpawns.Models.AreaTriggers;
using WDE.MapSpawns.Models.Pools;
using WDE.MapSpawns.Models.SpawnGroups;
using WDE.MapSpawns.Models.WorldPoints;
using WDE.QueryGenerators.Base;
using WDE.QueryGenerators.Generators.AreaTriggers;
using WDE.SqlQueryGenerator;

namespace WDE.MapSpawns.Test;

/// <summary>
/// Action-based undo/redo of the remaining 3D tools (pools, spawn groups, graveyards, spell
/// targets, area triggers): every mutation records the touched rows' before-values; the redo-side
/// is captured lazily at first undo. Focuses on the invariants that are easy to get wrong: object
/// identity, dirty/new/deleted bookkeeping round trips, id reservation, coalescing and
/// undo-across-save re-dirtying.
/// </summary>
public class ToolUndoTests
{
    private static IQueryGenerator<T> Generator<T>(string table) where T : class
    {
        var gen = Substitute.For<IQueryGenerator<T>>();
        gen.TableName.Returns(DatabaseTable.WorldTable(table));
        gen.TryDelete(Arg.Any<T>()).Returns(Queries.Raw(DataDatabaseType.World, $"-- delete {table}"));
        gen.TryDeleteAll(Arg.Any<T>()).Returns(Queries.Raw(DataDatabaseType.World, $"-- delete all {table}"));
        gen.TryInsert(Arg.Any<T>()).Returns(Queries.Raw(DataDatabaseType.World, $"-- insert {table}"));
        gen.TryBulkInsert(Arg.Any<IReadOnlyCollection<T>>()).Returns(Queries.Raw(DataDatabaseType.World, $"-- bulk insert {table}"));
        return gen;
    }

    private static IMainThread InlineMainThread()
    {
        var mainThread = Substitute.For<IMainThread>();
        mainThread.Schedule(Arg.Any<Func<Task<bool>>>()).Returns(ci => ci.Arg<Func<Task<bool>>>()());
        return mainThread;
    }

    // ------------------------------------------------------------------ pools --------------------

    private async Task<PoolEditorService> Pools()
    {
        var db = Substitute.For<IDatabaseProvider>();
        db.GetPoolTemplatesAsync().Returns(new List<IPoolTemplate>
        {
            new AbstractPoolTemplate { Entry = 1, Description = "Alpha", MaxLimit = 1 },
            new AbstractPoolTemplate { Entry = 2, Description = "Beta", MaxLimit = 1 },
        });
        db.GetPoolCreaturesAsync().Returns(new List<IPoolCreatureMember>
        {
            new AbstractPoolCreatureMember { Guid = 100, PoolEntry = 1, Chance = 25 },
            new AbstractPoolCreatureMember { Guid = 200, PoolEntry = 2, Chance = 0 },
        });
        db.GetPoolGameObjectsAsync().Returns(new List<IPoolGameObjectMember>());
        db.GetPoolCreatureEntryPoolsAsync().Returns(new List<IPoolCreatureEntryMember>());
        db.GetPoolGameObjectEntryPoolsAsync().Returns(new List<IPoolGameObjectEntryMember>());
        db.GetPoolNestingsAsync().Returns(new List<IPoolNesting>
        {
            new AbstractPoolNesting { PoolId = 2, MotherPool = 1, Chance = 50 },
        });

        var service = new PoolEditorService(db, Substitute.For<IMySqlExecutor>(), InlineMainThread(),
            new EventAggregator(),
            Generator<IPoolTemplate>("pool_template"),
            Generator<IPoolCreatureMember>("pool_creature"),
            Generator<IPoolGameObjectMember>("pool_gameobject"),
            Generator<IPoolCreatureEntryMember>("pool_creature_template"),
            Generator<IPoolGameObjectEntryMember>("pool_gameobject_template"),
            Generator<IPoolNesting>("pool_pool"),
            new[] { Substitute.For<IPoolSchemaInfoProvider>() });
        await service.LoadForMap(0);
        service.PumpPendingLoads();
        return service;
    }

    [Test]
    public async Task Pool_MemberMoveUndoRestoresBothPools()
    {
        var service = await Pools();
        var member = new PoolMember(true, 100);

        service.AddToPool(2, new[] { member }); // steals creature 100 from pool 1
        Assert.AreEqual(2u, service.PoolOf(member));

        service.Undo();
        Assert.AreEqual(1u, service.PoolOf(member), "the previous owner gets its member back");
        Assert.AreEqual(25f, service.GetDetails(1)!.DataOf(member).Chance, "per-member data survives the round trip");
        Assert.IsFalse(service.AnyDirty);

        service.Redo();
        Assert.AreEqual(2u, service.PoolOf(member));
        Assert.IsTrue(service.AnyDirty);
    }

    [Test]
    public async Task Pool_DeleteUndoRestoresChildNesting()
    {
        var service = await Pools();
        int structure = service.StructureRevision;

        service.DeletePool(1); // child pool 2 becomes top-level
        Assert.IsNull(service.GetDetails(2)!.MotherPool);

        service.Undo();
        Assert.IsNotNull(service.GetDetails(1));
        Assert.AreEqual(1u, service.GetDetails(2)!.MotherPool);
        Assert.AreEqual(50f, service.GetDetails(2)!.MotherChance);
        Assert.IsFalse(service.AnyDirty);
        Assert.Greater(service.StructureRevision, structure, "the tree must regroup after a restore");
    }

    [Test]
    public async Task Pool_CreateUndoAcrossSaveEmitsDelete()
    {
        var service = await Pools();
        var id = service.CreatePool("Gamma", Array.Empty<PoolMember>());
        await service.Save();
        Assert.IsFalse(service.AnyDirty);

        service.Undo(); // the pool is in the DB now - undoing the create must schedule its DELETE
        Assert.IsNull(service.GetDetails(id));
        Assert.IsTrue(service.AnyDirty);
        StringAssert.Contains("delete", service.BuildSaveQuery()!.QueryString.ToLower());

        service.Redo(); // back to the exact saved state = clean again
        Assert.IsNotNull(service.GetDetails(id));
        Assert.IsFalse(service.AnyDirty);
    }

    [Test]
    public async Task Pool_ChanceTypingCoalesces()
    {
        var service = await Pools();
        var member = new PoolMember(true, 100);
        for (int i = 1; i <= 5; i++)
            service.SetMemberChance(1, member, new PoolMemberData { Chance = 25 + i });

        Assert.IsTrue(service.CanUndo);
        service.Undo();
        Assert.AreEqual(25f, service.GetDetails(1)!.DataOf(member).Chance);
        Assert.IsFalse(service.CanUndo, "the typing burst must be one undo step");
    }

    // ------------------------------------------------------------- spawn groups ------------------

    private async Task<SpawnGroupEditorService> Groups()
    {
        var db = Substitute.For<IDatabaseProvider>();
        db.GetSpawnGroupTemplatesAsync().Returns(new List<ISpawnGroupTemplate>
        {
            new AbstractSpawnGroupTemplate { Id = 1, Name = "Alpha", Type = SpawnGroupTemplateType.Creature },
            new AbstractSpawnGroupTemplate { Id = 2, Name = "Beta", Type = SpawnGroupTemplateType.Creature },
        });
        db.GetSpawnGroupSpawnsAsync().Returns(new List<ISpawnGroupSpawn>
        {
            new AbstractSpawnGroupSpawn { TemplateId = 1, Guid = 100, Type = SpawnGroupTemplateType.Creature, SlotId = 0, Chance = 0 },
        });
        var schemaInfo = Substitute.For<ISpawnGroupSchemaInfoProvider>();
        var service = new SpawnGroupEditorService(db, Substitute.For<IMySqlExecutor>(), InlineMainThread(),
            new EventAggregator(),
            Generator<ISpawnGroupTemplate>("spawn_group"),
            Generator<ISpawnGroupSpawn>("spawn_group_spawn"),
            Generator<ISpawnGroupFormation>("spawn_group_formation"),
            Generator<ISpawnGroupRandomEntry>("spawn_group_entry"),
            Generator<ISpawnGroupLinkedGroup>("spawn_group_linked_group"),
            Generator<ISpawnGroupSquadMember>("spawn_group_squad"),
            new[] { schemaInfo });
        await service.LoadForMap(0);
        service.PumpPendingLoads();
        return service;
    }

    [Test]
    public async Task Group_DetailsEditRecordsAgainstPreparedBaseline()
    {
        var service = await Groups();
        var d = service.GetDetails(1);
        if (d == null)
            Assert.Inconclusive("core without advanced schema in this fixture");

        service.PrepareDetailsEdit(1); // what the inspector does each frame before drawing
        d!.Flags = 123;
        service.NotifyDetailsChanged(1);
        Assert.IsTrue(service.AnyDirty);

        service.Undo();
        Assert.AreEqual(0u, service.GetDetails(1)!.Flags);
        Assert.IsFalse(service.AnyDirty);
        Assert.AreSame(d, service.GetDetails(1), "restore must keep object identity");

        service.Redo();
        Assert.AreEqual(123u, service.GetDetails(1)!.Flags);
    }

    [Test]
    public async Task Group_MemberSlotSurvivesRemoveUndo()
    {
        var service = await Groups();
        var member = new SpawnGroupMember(true, 100);
        var slotBefore = service.GetDetails(1)?.SlotOf(100).SlotId;

        service.RemoveMember(1, member);
        Assert.IsNull(service.GroupOf(member));

        service.Undo();
        Assert.AreEqual(1u, service.GroupOf(member));
        if (slotBefore != null)
            Assert.AreEqual(slotBefore, service.GetDetails(1)!.SlotOf(100).SlotId);
        Assert.IsFalse(service.AnyDirty);
    }

    [Test]
    public async Task Group_BuildSaveQueryIsPure()
    {
        var service = await Groups();
        var d = service.GetDetails(1);
        if (d == null)
            Assert.Inconclusive("core without advanced schema in this fixture");

        // un-normalized slots + out-of-range spread: generating SQL twice must not touch the model
        service.PrepareDetailsEdit(1);
        d!.MemberSlots[100] = new SpawnGroupMemberSlot { SlotId = 5 };
        d.Formation = new SpawnGroupFormationData { Spread = 99f };
        service.NotifyDetailsChanged(1);

        var first = service.BuildSaveQuery()!.QueryString;
        Assert.AreEqual(5, d.MemberSlots[100].SlotId);
        Assert.AreEqual(99f, d.Formation!.Spread);
        Assert.AreEqual(first, service.BuildSaveQuery()!.QueryString);
    }

    // ------------------------------------------------------------- world points ------------------

    private async Task<SafeLocEditorService> SafeLocs()
    {
        var db = Substitute.For<IDatabaseProvider>();
        db.GetWorldSafeLocsAsync().Returns(new List<IWorldSafeLoc>
        {
            new AbstractWorldSafeLoc { Id = 1, Map = 0, X = 10, Y = 20, Z = 30, O = 0, Name = "Graveyard" },
        });
        db.GetGraveyardLinksAsync().Returns(new List<IGraveyardLink>
        {
            new AbstractGraveyardLink { SafeLocId = 1, GhostLoc = 12, LinkKind = GraveyardLinkKind.Area, Faction = 0 },
        });
        var service = new SafeLocEditorService(db, Substitute.For<IMySqlExecutor>(), InlineMainThread(),
            new EventAggregator(),
            Generator<IWorldSafeLoc>("world_safe_locs"),
            Generator<IGraveyardLink>("game_graveyard_zone"));
        await service.LoadForMap(0);
        service.PumpPendingLoads();
        return service;
    }

    [Test]
    public async Task SafeLoc_TransformDragCoalescesAndBumpsRevision()
    {
        var service = await SafeLocs();
        int revision = service.Revision;
        for (int frame = 0; frame < 30; frame++)
            service.SetTransform(1, new Vector3(10 + frame, 20, 30), 0.5f);

        service.Undo();
        Assert.AreEqual(new Vector3(10, 20, 30), service.Locs[1].Position);
        Assert.AreEqual(0f, service.Locs[1].Orientation);
        Assert.IsFalse(service.CanUndo, "the whole drag must be one undo step");
        Assert.IsFalse(service.AnyDirty);
        Assert.Greater(service.Revision, revision, "observers rebuild off Revision");
    }

    [Test]
    public async Task SafeLoc_DeleteUndoRestoresLinksAndIdReservation()
    {
        var service = await SafeLocs();
        var loc = service.Locs[1];
        service.DeleteLoc(1);
        Assert.IsTrue(service.AnyDirty);

        service.Undo();
        Assert.AreSame(loc, service.Locs[1], "the same instance is reinserted");
        Assert.AreEqual(1, service.Locs[1].Links.Count);
        Assert.IsFalse(service.AnyDirty);

        service.Redo();
        Assert.IsFalse(service.Locs.ContainsKey(1));
        // the pending-deleted id stays reserved - a new loc must not reuse it
        uint newId = service.CreateAt(0, new Vector3(1, 2, 3), 0f);
        Assert.AreNotEqual(1u, newId);
    }

    [Test]
    public async Task SafeLoc_LinkSnapshotIsDeepCloned()
    {
        var service = await SafeLocs();
        service.AddLink(1, new GraveyardLinkRow { GhostLoc = 99, Kind = GraveyardLinkKind.Area });
        service.SetLinkFaction(1, 0, 469); // mutating a link AFTER the add's capture

        service.Undo(); // undo the faction change only
        Assert.AreEqual(0u, service.Locs[1].Links[0].Faction);
        Assert.AreEqual(2, service.Locs[1].Links.Count);

        service.Undo(); // undo the add
        Assert.AreEqual(1, service.Locs[1].Links.Count);
    }

    private async Task<SpellTargetEditorService> SpellTargets()
    {
        var db = Substitute.For<IDatabaseProvider>();
        db.GetSpellTargetPositionsAsync().Returns(new List<ISpellTargetPosition>
        {
            new AbstractSpellTargetPosition { SpellId = 442, Map = 0, X = 1, Y = 2, Z = 3, O = 0 },
        });
        var parameterFactory = Substitute.For<IParameterFactory>();
        parameterFactory.Factory("SpellParameter").Returns(new Parameter
        {
            Items = new Dictionary<long, SelectOption> { [442] = new("Fireball") }
        });
        var mainThread = Substitute.For<IMainThread>();
        mainThread.Schedule(Arg.Any<Func<Task<bool>>>()).Returns(ci => ci.Arg<Func<Task<bool>>>()());
        mainThread.Schedule(Arg.Any<Func<Dictionary<uint, string>>>())
            .Returns(ci => Task.FromResult(ci.Arg<Func<Dictionary<uint, string>>>()()));
        var service = new SpellTargetEditorService(db, Substitute.For<IMySqlExecutor>(), mainThread,
            new EventAggregator(), parameterFactory,
            Generator<ISpellTargetPosition>("spell_target_position"));
        await service.LoadForMap(0);
        service.PumpPendingLoads();
        return service;
    }

    [Test]
    public async Task SpellTarget_RecreateOverPendingDeleteRoundTrips()
    {
        var service = await SpellTargets();
        service.DeletePosition(442);
        service.CreateForSpell(442, 1, new Vector3(9, 9, 9), 0f); // swallows the pending delete

        service.Undo(); // back to "deleted"
        Assert.IsFalse(service.Positions.ContainsKey(442));
        Assert.IsTrue(service.AnyDirty, "the pending DELETE must survive the undo");

        service.Undo(); // back to the loaded row
        Assert.AreEqual(new Vector3(1, 2, 3), service.Positions[442].Position);
        Assert.IsFalse(service.AnyDirty);
    }

    // ------------------------------------------------------------- area triggers -----------------

    private AreaTriggerEditorService AreaTriggers()
    {
        var config = Substitute.For<IAreaTriggerEditorConfig>();
        var service = new AreaTriggerEditorService(Substitute.For<IDatabaseProvider>(),
            Substitute.For<IMySqlExecutor>(), InlineMainThread(), new EventAggregator(),
            Substitute.For<IParameterFactory>(), config,
            Generator<IAreaTriggerTeleport>("areatrigger_teleport"),
            Generator<IAreaTriggerTavern>("areatrigger_tavern"),
            Generator<IAreaTriggerQuestRelation>("areatrigger_involvedrelation"),
            Generator<IScriptedAreaTrigger>("scripted_areatrigger"));
        return service;
    }

    [Test]
    public void AreaTrigger_CreateEditDeleteRoundTrips()
    {
        var service = AreaTriggers();
        var row = service.CreateTeleport(7, 0, new Vector3(1, 1, 1), 0f);

        var fields = AreaTriggerTeleportFields.From(row);
        fields.Name = "Portal";
        service.UpdateTeleport(7, fields, AreaTriggerEditKind.TeleportFields);
        service.DeleteTeleport(7);
        Assert.IsFalse(service.AnyDirty, "create+delete of a never-saved row nets to no SQL");

        service.Undo(); // delete
        Assert.AreSame(row, service.Teleports[7], "the same instance is reinserted");
        Assert.AreEqual("Portal", row.Name);

        service.Undo(); // edit
        Assert.IsNull(row.Name);

        service.Undo(); // create
        Assert.IsFalse(service.Teleports.ContainsKey(7));
        Assert.IsFalse(service.AnyDirty);
    }

    [Test]
    public void AreaTrigger_SideRowSetRemoveRoundTrips()
    {
        var service = AreaTriggers();
        int revision = service.Revision;
        service.SetTavern(3, true, "Inn");
        service.SetQuestRelation(3, 1234);
        service.SetScriptName(3, "at_test");
        service.SetTavern(3, false, null);

        service.Undo(); // tavern back
        Assert.AreEqual("Inn", service.Taverns[3]);
        service.Undo(); // script gone
        Assert.IsFalse(service.ScriptNames.ContainsKey(3));
        service.Undo(); // quest gone
        Assert.IsFalse(service.QuestRelations.ContainsKey(3));
        service.Undo(); // tavern gone
        Assert.IsFalse(service.Taverns.ContainsKey(3));
        Assert.IsFalse(service.AnyDirty);
        Assert.Greater(service.Revision, revision);

        service.Redo();
        Assert.AreEqual("Inn", service.Taverns[3]);
    }

    [Test]
    public void AreaTrigger_DragCoalescesPerTrigger()
    {
        var service = AreaTriggers();
        var row = service.CreateTeleport(7, 0, new Vector3(0, 0, 0), 0f);
        for (int frame = 1; frame <= 40; frame++)
        {
            var fields = AreaTriggerTeleportFields.From(row);
            fields.Position = new Vector3(frame, 0, 0);
            service.UpdateTeleport(7, fields, AreaTriggerEditKind.MoveDestination);
        }

        service.Undo(); // the whole drag
        Assert.AreEqual(new Vector3(0, 0, 0), row.Position);
        service.Undo(); // the create
        Assert.IsFalse(service.Teleports.ContainsKey(7));
        Assert.IsFalse(service.CanUndo);
    }
}
