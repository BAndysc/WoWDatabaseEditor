using System.Linq;
using System.Numerics;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.MapSpawns.Models.Waypoints;

namespace WDE.MapSpawns.Test;

/// <summary>
/// The waypoint editor's undo/redo: every EditablePath mutation records a pre-change snapshot;
/// continuous gestures (per-frame drags of the same point, per-keystroke field typing) coalesce
/// into one undo step; restoring also restores the dirty flag, so undoing everything reads as
/// "never touched" again.
/// </summary>
public class EditablePathUndoTests
{
    private static EditablePath Path(int points = 0)
    {
        var path = new EditablePath(WaypointSource.TrinityWaypointData, 10,
            Enumerable.Range(0, points).Select(i => new UniversalWaypoint { PointId = (uint)i + 1, X = i, Y = 0, Z = 0 }));
        return path;
    }

    [TestCase(0u)]
    [TestCase(1u)]
    public void PointsKeepTheirIds(uint first)
    {
        var path = new EditablePath(WaypointSource.TrinityWaypointData, 10, [new UniversalWaypoint { PointId = first }, new UniversalWaypoint { PointId = first + 1 }]);
        path.Append(new Vector3(5, 5, 5));
        Assert.AreEqual(new[] { first, first + 1, first + 2 }, path.Points.Select(p => p.PointId).ToArray());
    }

    [Test]
    public void FreshPathHasNoUndo()
    {
        var path = Path(3);
        Assert.IsFalse(path.CanUndo);
        Assert.IsFalse(path.CanRedo);
        Assert.IsFalse(path.Undo());
    }

    [Test]
    public void AppendUndoRestoresCountAndDirtyFlag()
    {
        var path = Path(2);
        path.Append(new Vector3(5, 5, 5));
        Assert.AreEqual(3, path.Points.Count);
        Assert.IsTrue(path.IsDirty);

        Assert.IsTrue(path.Undo());
        Assert.AreEqual(2, path.Points.Count);
        Assert.IsFalse(path.IsDirty, "undoing the only edit must clear the dirty flag");
        Assert.IsTrue(path.CanRedo);

        Assert.IsTrue(path.Redo());
        Assert.AreEqual(3, path.Points.Count);
        Assert.IsTrue(path.IsDirty);
    }

    [Test]
    public void RemoveUndoRestoresThePointAndReindexes()
    {
        var path = Path(3);
        var removed = path.Points[1];
        path.RemoveAt(1);
        Assert.AreEqual(2, path.Points.Count);

        path.Undo();
        Assert.AreEqual(3, path.Points.Count);
        Assert.AreEqual(removed.X, path.Points[1].X);
        Assert.AreEqual(2u, path.Points[1].PointId, "restored points keep their sequential 1-based ids");
    }

    [Test]
    public void ContinuousDragOfOnePointCoalescesIntoOneUndoStep()
    {
        var path = Path(2);
        // a drag = many SetPosition calls for the same index within the coalesce window
        for (int frame = 0; frame < 50; frame++)
            path.SetPosition(1, new Vector3(frame, frame, 0));
        Assert.AreEqual(49, path.Points[1].X);

        Assert.IsTrue(path.Undo());
        Assert.AreEqual(1, path.Points[1].X, "one undo reverts the whole drag");
        Assert.IsFalse(path.CanUndo, "the drag must be a single undo step");
    }

    [Test]
    public void MovesOfDifferentPointsAreSeparateUndoSteps()
    {
        var path = Path(3);
        path.SetPosition(0, new Vector3(100, 0, 0));
        path.SetPosition(2, new Vector3(200, 0, 0));

        path.Undo();
        Assert.AreEqual(100, path.Points[0].X);
        Assert.AreEqual(2, path.Points[2].X);

        path.Undo();
        Assert.AreEqual(0, path.Points[0].X);
        Assert.IsFalse(path.CanUndo);
    }

    [Test]
    public void StructuralEditBreaksCoalescing()
    {
        var path = Path(2);
        path.SetPosition(1, new Vector3(9, 9, 9));
        path.Append(new Vector3(1, 1, 1));
        path.SetPosition(1, new Vector3(7, 7, 7)); // same index again, but after an append

        path.Undo();
        Assert.AreEqual(9, path.Points[1].X);
        path.Undo();
        Assert.AreEqual(2, path.Points.Count);
        path.Undo();
        Assert.AreEqual(1, path.Points[1].X);
    }

    [Test]
    public void NewEditClearsRedo()
    {
        var path = Path(1);
        path.Append(new Vector3(1, 1, 1));
        path.Undo();
        Assert.IsTrue(path.CanRedo);

        path.Append(new Vector3(2, 2, 2));
        Assert.IsFalse(path.CanRedo);
        Assert.AreEqual(2, path.Points[1].X);
    }

    [Test]
    public void UndoBreaksCoalescingOfTheNextSameKindEdit()
    {
        var path = Path(2);
        path.SetPosition(1, new Vector3(5, 0, 0));
        path.Undo();
        path.SetPosition(1, new Vector3(6, 0, 0)); // must NOT merge into the undone gesture

        path.Undo();
        Assert.AreEqual(1, path.Points[1].X);
    }

    [Test]
    public void HeaderAndNameEditsAreUndoable()
    {
        var path = new EditablePath(WaypointSource.MangosWaypointPath, 4, null);
        path.UpdatePathName("patrol");
        Assert.IsTrue(path.IsDirty);
        path.Undo();
        Assert.IsNull(path.PathName);
        Assert.IsFalse(path.IsDirty);

        path.SetHeaderLoaded(new WaypointPathHeader { PathId = 4, MoveType = 0 });
        path.UpdateHeader(new WaypointPathHeader { PathId = 4, MoveType = 2 });
        Assert.AreEqual(2, path.Header!.Value.MoveType);
        path.Undo();
        Assert.AreEqual(0, path.Header!.Value.MoveType);
    }

    [Test]
    public void UpdatePointCoalescesPerPoint()
    {
        var path = Path(2);
        var p = path.Points[0];
        p.Delay = 100;
        path.UpdatePoint(0, p); // typing keystroke 1
        p.Delay = 1000;
        path.UpdatePoint(0, p); // typing keystroke 2

        path.Undo();
        Assert.IsNull(path.Points[0].Delay, "both keystrokes revert in one step");
        Assert.IsFalse(path.CanUndo);
    }

    [Test]
    public void ReplaceAllPointsIsOneUndoStep()
    {
        var path = Path(3);
        path.ReplaceAllPoints(new[]
        {
            new UniversalWaypoint { X = 50 },
            new UniversalWaypoint { X = 60 },
        });
        Assert.AreEqual(2, path.Points.Count);

        path.Undo();
        Assert.AreEqual(3, path.Points.Count);
        Assert.AreEqual(0, path.Points[0].X);
    }

    [Test]
    public void UndoBumpsVersionForTheRenderer()
    {
        var path = Path(2);
        path.SetPosition(0, new Vector3(1, 2, 3));
        int version = path.Version;
        path.Undo();
        Assert.Greater(path.Version, version);
    }

    [Test]
    public void UndoAfterSaveRestoresPreSaveStateAsDirty()
    {
        var path = Path(1);
        path.Append(new Vector3(1, 1, 1));
        path.ClearDirty(); // what Save() does
        path.Append(new Vector3(2, 2, 2));

        path.Undo();
        Assert.AreEqual(2, path.Points.Count);
        Assert.IsFalse(path.IsDirty, "back at the just-saved state = clean");

        path.Undo();
        Assert.AreEqual(1, path.Points.Count);
        Assert.IsTrue(path.IsDirty, "past the save point the path differs from the DB again");
    }
}
