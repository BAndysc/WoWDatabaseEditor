using System.Collections.Generic;
using System.Linq;
using NSubstitute;
using NUnit.Framework;
using Prism.Events;
using WDE.Common.Database;
using WDE.Common.Tasks;
using WDE.Common.Utils;
using WDE.MapSpawns.Models;
using WDE.MapSpawns.Models.Formations;
using WDE.MapSpawns.ViewModels;
using WDE.QueryGenerators.Base;

namespace WDE.MapSpawns.Test;

/// <summary>
/// The formation editor's undo/redo: full-state snapshots inside the service (rows are cheap value
/// data), coalescing per (kind, member) so a member drag's per-frame SetGeometry stream and the
/// inspector's per-keystroke EditParams collapse into one step each. The world has no spawns in
/// these tests, so the restore's member re-placement is a no-op - covered manually in-app.
/// </summary>
public class FormationUndoTests
{
    private FormationEditorService service = null!;

    [SetUp]
    public void SetUp()
    {
        var container = Substitute.For<ISpawnsContainer>();
        container.Spawns.Returns(new FlatTreeList<SpawnEntry, SpawnInstance>(new List<SpawnEntry>()));
        service = new FormationEditorService(container,
            Substitute.For<ISpawnSelectionService>(),
            Substitute.For<IDatabaseProvider>(),
            Substitute.For<IMySqlExecutor>(),
            Substitute.For<IMainThread>(),
            Substitute.For<IEventAggregator>(),
            Substitute.For<IQueryGenerator<ICreatureFormation>>(), []);
    }

    private EditableFormation AddRow(uint leader, uint member, float dist = 5f, float angle = 90f)
    {
        // seeded directly as "loaded from the DB" (clean) - Add() needs live creature spawns
        var f = new EditableFormation(leader, member, dist, angle, 0, 0, 0);
        service.LoadedFormations.Add(f);
        return f;
    }

    [Test]
    public void FreshServiceHasNoUndo()
    {
        AddRow(1, 2);
        Assert.IsFalse(service.CanUndo);
        Assert.IsFalse(service.CanRedo);
    }

    [Test]
    public void EditParamsUndoRestoresValuesAndDirtyState()
    {
        var f = AddRow(1, 2);
        service.EditParams(f, 8f, 180f, 1, 2, 3);
        Assert.IsTrue(service.AnyDirty);

        service.Undo();
        var restored = service.LoadedFormations.Single();
        Assert.AreEqual(5f, restored.Dist);
        Assert.AreEqual(90f, restored.Angle);
        Assert.AreEqual(0u, restored.GroupAi);
        Assert.IsFalse(service.AnyDirty, "undoing the only edit must read as untouched again");

        service.Redo();
        Assert.AreEqual(8f, service.LoadedFormations.Single().Dist);
        Assert.IsTrue(service.AnyDirty);
    }

    [Test]
    public void EditParamsBurstsForOneLinkCoalesceIntoOneStep()
    {
        var f = AddRow(1, 2);
        // per-keystroke / per-scrub commits arrive as many EditParams calls within the window
        for (int i = 1; i <= 20; i++)
            service.EditParams(f, 5f + i, 90f, 0, 0, 0);

        service.Undo();
        Assert.AreEqual(5f, service.LoadedFormations.Single().Dist, "one undo reverts the whole burst");
        Assert.IsFalse(service.CanUndo);
    }

    [Test]
    public void EditsOfDifferentLinksAreSeparateSteps()
    {
        var a = AddRow(1, 2);
        var b = AddRow(1, 3);
        service.EditParams(a, 10f, 90f, 0, 0, 0);
        service.EditParams(b, 20f, 90f, 0, 0, 0);

        service.Undo();
        Assert.AreEqual(10f, service.LoadedFormations.First(x => x.MemberGuid == 2).Dist);
        Assert.AreEqual(5f, service.LoadedFormations.First(x => x.MemberGuid == 3).Dist);

        service.Undo();
        Assert.AreEqual(5f, service.LoadedFormations.First(x => x.MemberGuid == 2).Dist);
        Assert.IsFalse(service.CanUndo);
    }

    [Test]
    public void RemoveUndoRestoresTheLinkAndCleanState()
    {
        var f = AddRow(1, 2);
        service.Remove(f);
        Assert.AreEqual(0, service.LoadedFormations.Count);
        Assert.IsTrue(service.AnyDirty, "a removal must be pending (dirty leader)");

        service.Undo();
        Assert.AreEqual(1, service.LoadedFormations.Count);
        Assert.AreEqual(2u, service.LoadedFormations.Single().MemberGuid);
        Assert.IsFalse(service.AnyDirty);

        service.Redo();
        Assert.AreEqual(0, service.LoadedFormations.Count);
        Assert.IsTrue(service.AnyDirty);
    }

    [Test]
    public void RemoveBreaksParamCoalescing()
    {
        var a = AddRow(1, 2);
        var b = AddRow(1, 3);
        service.EditParams(a, 10f, 90f, 0, 0, 0);
        service.Remove(b);
        // same link edited again right after - must NOT merge into the pre-remove step
        service.EditParams(service.LoadedFormations.Single(x => x.MemberGuid == 2), 15f, 90f, 0, 0, 0);

        service.Undo();
        Assert.AreEqual(10f, service.LoadedFormations.Single(x => x.MemberGuid == 2).Dist);
        service.Undo();
        Assert.AreEqual(2, service.LoadedFormations.Count);
        service.Undo();
        Assert.AreEqual(5f, service.LoadedFormations.Single(x => x.MemberGuid == 2).Dist);
    }

    [Test]
    public void NewEditClearsRedo()
    {
        var f = AddRow(1, 2);
        service.Remove(f);
        service.Undo();
        Assert.IsTrue(service.CanRedo);

        service.EditParams(service.LoadedFormations.Single(), 7f, 90f, 0, 0, 0);
        Assert.IsFalse(service.CanRedo);
    }

    [Test]
    public void SelectionSurvivesUndoByLinkIdentity()
    {
        var f = AddRow(1, 2);
        service.Selected = f;
        service.EditParams(f, 9f, 45f, 0, 0, 0);

        service.Undo();
        // the restore rebuilds row objects - the selection must re-resolve to the same LINK
        Assert.IsNotNull(service.Selected);
        Assert.AreEqual(2u, service.Selected!.MemberGuid);
        Assert.IsTrue(service.LoadedFormations.Contains(service.Selected));
    }

    [Test]
    public void UndoOfARemovedSelectionClearsIt()
    {
        var a = AddRow(1, 2);
        service.Remove(a); // Remove clears Selected when it pointed at the removed link
        service.Selected = null;
        service.Undo();
        Assert.IsNull(service.Selected);
    }
}
