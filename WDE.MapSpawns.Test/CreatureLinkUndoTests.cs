using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NSubstitute;
using NUnit.Framework;
using Prism.Events;
using WDE.Common.Database;
using WDE.Common.Tasks;
using WDE.Common.Utils;
using WDE.MapSpawns.Models;
using WDE.MapSpawns.Models.CreatureLinking;
using WDE.MapSpawns.ViewModels;
using WDE.QueryGenerators.Base;
using WDE.SqlQueryGenerator;

namespace WDE.MapSpawns.Test;

/// <summary>
/// CreatureLinkEditorService undo/redo semantics: whole-state snapshots recorded before every
/// mutation (add/re-link/remove, flags, search range), per-keystroke search-range coalescing,
/// deletion-tracking rollback, selection re-resolution by row key, the save-generation rule (a
/// snapshot from before a save restores dirty; undoing a saved creation emits a DELETE) and the
/// reload/Revert history reset. Loaded state: creatures 1/2/3 on map 0, guid link 2 -> 1 (flag 1)
/// and template link 100 -> 200 (flag 2, range 10).
/// </summary>
public class CreatureLinkUndoTests
{
    private IDatabaseProvider databaseProvider = null!;
    private IMySqlExecutor mySqlExecutor = null!;
    private IQueryGenerator<ICreatureLinking> guidGen = null!;
    private IQueryGenerator<ICreatureLinkingTemplate> templateGen = null!;
    private CreatureLinkEditorService service = null!;

    private static CreatureSpawnInstance Creature(uint guid, uint entry)
    {
        var data = Substitute.For<ICreature>();
        data.Guid.Returns(guid);
        data.Entry.Returns(entry);
        var template = Substitute.For<ICreatureTemplate>();
        template.Entry.Returns(entry);
        template.Name.Returns("creature " + entry);
        return new CreatureSpawnInstance(data, template);
    }

    [SetUp]
    public async Task SetUp()
    {
        databaseProvider = Substitute.For<IDatabaseProvider>();
        databaseProvider.GetCreatureLinkingsAsync().Returns(new List<ICreatureLinking>
        {
            new AbstractCreatureLinking { Guid = 2, MasterGuid = 1, Flag = 1 },
        });
        databaseProvider.GetCreatureLinkingTemplatesAsync().Returns(new List<ICreatureLinkingTemplate>
        {
            new AbstractCreatureLinkingTemplate { Entry = 100, Map = 0, MasterEntry = 200, Flag = 2, SearchRange = 10 },
        });

        var entryTemplate = Substitute.For<ICreatureTemplate>();
        entryTemplate.Entry.Returns(100u);
        entryTemplate.Name.Returns("creature 100");
        var entryNode = new SpawnEntry(entryTemplate);
        entryNode.Spawns.Add(Creature(1, 100));
        entryNode.Spawns.Add(Creature(2, 100));
        entryNode.Spawns.Add(Creature(3, 100));
        var spawnsContainer = Substitute.For<ISpawnsContainer>();
        spawnsContainer.Spawns.Returns(new FlatTreeList<SpawnEntry, SpawnInstance>(new List<SpawnEntry> { entryNode }));

        mySqlExecutor = Substitute.For<IMySqlExecutor>();
        var mainThread = Substitute.For<IMainThread>();
        mainThread.Schedule(Arg.Any<Func<Task<bool>>>()).Returns(ci => ci.Arg<Func<Task<bool>>>()());

        // raw queries embed the row key so tests can assert WHICH row a DELETE/INSERT targets
        guidGen = Substitute.For<IQueryGenerator<ICreatureLinking>>();
        guidGen.TableName.Returns(DatabaseTable.WorldTable("creature_linking"));
        guidGen.TryDelete(Arg.Any<ICreatureLinking>())
            .Returns(ci => Queries.Raw(DataDatabaseType.World, $"-- delete creature_linking {ci.Arg<ICreatureLinking>().Guid}"));
        guidGen.TryInsert(Arg.Any<ICreatureLinking>())
            .Returns(ci => Queries.Raw(DataDatabaseType.World, $"-- insert creature_linking {ci.Arg<ICreatureLinking>().Guid}"));
        templateGen = Substitute.For<IQueryGenerator<ICreatureLinkingTemplate>>();
        templateGen.TableName.Returns(DatabaseTable.WorldTable("creature_linking_template"));
        templateGen.TryDelete(Arg.Any<ICreatureLinkingTemplate>())
            .Returns(ci => Queries.Raw(DataDatabaseType.World, $"-- delete creature_linking_template {ci.Arg<ICreatureLinkingTemplate>().Entry}"));
        templateGen.TryInsert(Arg.Any<ICreatureLinkingTemplate>())
            .Returns(ci => Queries.Raw(DataDatabaseType.World, $"-- insert creature_linking_template {ci.Arg<ICreatureLinkingTemplate>().Entry}"));

        service = new CreatureLinkEditorService(spawnsContainer, databaseProvider, mySqlExecutor,
            mainThread, new EventAggregator(), guidGen, templateGen);

        await service.LoadForMap(0);
        service.PumpPendingLoads();
    }

    private EditableCreatureLink GuidLink(uint guid) => service.GuidLinks.Single(x => x.Guid == guid);
    private EditableCreatureLinkTemplate Template() => service.TemplateLinks.Single();

    [Test]
    public void Load_ProducesNoUndoHistory()
    {
        Assert.AreEqual(1, service.GuidLinks.Count);
        Assert.AreEqual(1, service.TemplateLinks.Count);
        Assert.IsFalse(service.CanUndo);
        Assert.IsFalse(service.CanRedo);
        Assert.IsFalse(service.AnyDirty);
    }

    [Test]
    public void AddLink_UndoRemovesIt_RedoRestoresItDirtyAndSelected()
    {
        var added = service.AddGuidLink(3, 1);
        Assert.IsNotNull(added);
        Assert.AreSame(added, service.Selected);
        Assert.IsTrue(service.CanUndo);

        service.Undo();
        Assert.IsFalse(service.GuidLinks.Any(x => x.Guid == 3));
        Assert.IsNull(service.Selected);
        Assert.IsFalse(service.AnyDirty);
        Assert.IsTrue(service.CanRedo);

        service.Redo();
        var restored = GuidLink(3);
        Assert.AreEqual(1u, restored.MasterGuid);
        Assert.IsTrue(restored.IsDirty);
        Assert.AreSame(restored, service.Selected);
    }

    [Test]
    public void Relink_UndoRestoresPreviousMasterFlagAndCleanState()
    {
        Assert.IsFalse(GuidLink(2).IsDirty);

        // re-link: replaces master 1 with 3, keeps the flag, forces dirty
        service.AddGuidLink(2, 3);
        Assert.AreEqual(3u, GuidLink(2).MasterGuid);
        Assert.IsTrue(GuidLink(2).IsDirty);

        service.Undo();
        var restored = GuidLink(2);
        Assert.AreEqual(1u, restored.MasterGuid);
        Assert.AreEqual(1u, restored.Flag);
        Assert.IsFalse(restored.IsDirty);
        Assert.IsFalse(service.AnyDirty);
    }

    [Test]
    public void RemoveOriginal_UndoRestoresRowSelectionAndDeletionTracking()
    {
        var link = GuidLink(2);
        service.Selected = link;
        service.RemoveGuidLink(link);
        Assert.IsTrue(service.AnyDirty); // the pending DELETE counts as a change
        Assert.IsNull(service.Selected);

        service.Undo();
        var restored = GuidLink(2);
        Assert.IsFalse(restored.IsDirty);
        Assert.IsFalse(service.AnyDirty); // the pending DELETE was rolled back too
        Assert.AreSame(restored, service.Selected);

        service.Redo();
        Assert.IsFalse(service.GuidLinks.Any(x => x.Guid == 2));
        var query = service.BuildSaveQuery();
        Assert.IsNotNull(query);
        StringAssert.Contains("-- delete creature_linking 2", query!.QueryString);
    }

    [Test]
    public void SearchRange_PerKeystrokeEditsCoalesceIntoOneUndoStep()
    {
        var link = Template();
        service.SetLinkSearchRange(link, 11);
        service.SetLinkSearchRange(link, 12);
        service.SetLinkSearchRange(link, 13);
        Assert.AreEqual(13u, link.SearchRange);
        Assert.IsTrue(link.IsDirty);

        service.Undo();
        Assert.AreEqual(10u, link.SearchRange);
        Assert.IsFalse(link.IsDirty);
        Assert.IsFalse(service.CanUndo); // the whole typing gesture was ONE step
    }

    [Test]
    public void DifferentEditKind_BreaksSearchRangeCoalescing()
    {
        var link = Template();
        service.SetLinkSearchRange(link, 11);
        service.SetLinkFlag(link, 6);
        service.SetLinkSearchRange(link, 12);

        service.Undo();
        Assert.AreEqual(11u, link.SearchRange);
        Assert.AreEqual(6u, link.Flag);
        service.Undo();
        Assert.AreEqual(2u, link.Flag);
        service.Undo();
        Assert.AreEqual(10u, link.SearchRange);
        Assert.IsFalse(link.IsDirty);
        Assert.IsFalse(service.CanUndo);
    }

    [Test]
    public void UndoAfterRestore_DoesNotCoalesceWithTheRestoredGesture()
    {
        var link = Template();
        service.SetLinkSearchRange(link, 11);
        service.Undo();
        // immediately typing again must be a NEW undo step, even inside the time window
        service.SetLinkSearchRange(link, 12);
        service.Undo();
        Assert.AreEqual(10u, link.SearchRange);
    }

    [Test]
    public async Task UndoAcrossSave_RestoresDirtyAndEmitsDeleteForSavedCreation()
    {
        service.AddGuidLink(3, 1);
        service.SetLinkFlag(GuidLink(2), 5);
        await service.Save();
        Assert.IsFalse(service.AnyDirty);

        // undo the flag edit: flag 5 is what the DB has now, so flag 1 is a pending change again
        service.Undo();
        Assert.AreEqual(1u, GuidLink(2).Flag);
        Assert.IsTrue(GuidLink(2).IsDirty);

        // undo the (saved) creation: the DB row must be deleted by the next save
        service.Undo();
        Assert.IsFalse(service.GuidLinks.Any(x => x.Guid == 3));
        Assert.IsTrue(GuidLink(2).IsDirty); // still differs from the saved flag 5
        var query = service.BuildSaveQuery();
        Assert.IsNotNull(query);
        StringAssert.Contains("-- delete creature_linking 3", query!.QueryString);
        StringAssert.Contains("-- insert creature_linking 2", query.QueryString);
    }

    [Test]
    public async Task RedoAcrossSave_RestoresTheSavedStateClean()
    {
        service.SetLinkFlag(GuidLink(2), 5);
        await service.Save();

        service.Undo();
        Assert.IsTrue(GuidLink(2).IsDirty);

        // redo lands exactly on the state the save wrote, captured AFTER the generation bump
        service.Redo();
        Assert.AreEqual(5u, GuidLink(2).Flag);
        Assert.IsFalse(GuidLink(2).IsDirty);
        Assert.IsFalse(service.AnyDirty);
    }

    [Test]
    public async Task Reload_ClearsUndoHistory()
    {
        service.AddGuidLink(3, 1);
        Assert.IsTrue(service.CanUndo);

        await service.LoadForMap(0);
        service.PumpPendingLoads();
        Assert.IsFalse(service.CanUndo);
        Assert.IsFalse(service.CanRedo);
        Assert.IsFalse(service.AnyDirty);
    }
}
