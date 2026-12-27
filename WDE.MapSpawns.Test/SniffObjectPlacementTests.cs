using System.Numerics;
using NUnit.Framework;
using WDE.SniffRenderer.Rendering;

namespace WDE.MapSpawns.Test;

public class SniffObjectPlacementTests
{
    [Test]
    public void GameObjectCreateUsesStationaryPosition()
    {
        var go = new SniffObject();
        go.SetCreatePlacement(1000, null, 0, new Vector3(-8913.5f, 554.2f, 94.1f), 2.5f, null);

        Assert.AreEqual(new Vector3(-8913.5f, 554.2f, 94.1f), go.Position.GetValueAt(1000));
        Assert.AreEqual(new Vector3(-8913.5f, 554.2f, 94.1f), go.Position.GetValueAt(60000));
        Assert.AreEqual(2.5f, go.Orientation.GetValueAt(60000));
        Assert.IsNull(go.Rotation.GetValueAt(60000));
    }

    [Test]
    public void MovementBlockWinsOverStationary()
    {
        var unit = new SniffObject();
        unit.SetCreatePlacement(0, new Vector3(1, 2, 3), 1f, new Vector3(9, 9, 9), 2f, null);

        Assert.AreEqual(new Vector3(1, 2, 3), unit.Position.GetValueAt(0));
        Assert.AreEqual(1f, unit.Orientation.GetValueAt(0));
    }

    [Test]
    public void GameObjectRotationIsKeptOnlyWhenUnit()
    {
        var go = new SniffObject();
        var tilt = Quaternion.CreateFromYawPitchRoll(0.3f, 0.2f, 0.1f);
        go.SetCreatePlacement(0, null, 0, Vector3.One, 0, tilt);
        Assert.AreEqual(tilt, go.Rotation.GetValueAt(10));

        // respawn with an empty (0, 0, 0, 0) rotation: back to the orientation
        go.SetCreatePlacement(500, null, 0, Vector3.One, 1.5f, default(Quaternion));
        Assert.IsNull(go.Rotation.GetValueAt(600));
        Assert.AreEqual(1.5f, go.Orientation.GetValueAt(600));
    }

    [Test]
    public void CreateWithoutAnyPositionKeepsTheLastOne()
    {
        var go = new SniffObject();
        go.SetCreatePlacement(0, null, 0, new Vector3(5, 6, 7), 0, null);
        go.SetCreatePlacement(100, null, 0, null, 0, null);
        Assert.AreEqual(new Vector3(5, 6, 7), go.Position.GetValueAt(200));
    }

    [Test]
    public void GameObjectDefaultsToReadyState()
    {
        var go = new SniffObject();
        Assert.AreEqual(1, go.GameObjectState.GetValueAt(0));
        go.GameObjectState.Add(2000, 0);
        Assert.AreEqual(1, go.GameObjectState.GetValueAt(1999));
        Assert.AreEqual(0, go.GameObjectState.GetValueAt(2000));
    }

    [Test]
    public void WhatIsNoPlaceIsNotRecorded()
    {
        var player = new SniffObject();
        player.AddPosition(0, new Vector3(-8230.5f, 2010.2f, 129.07f));
        // what a movement packet of a client which the parser reads wrongly looks like
        player.AddPosition(1000, new Vector3(-82379940, 0.00019477932f, 7.584191e+22f));
        player.AddPosition(2000, new Vector3(-2.060027e-18f, -3.8506711e-13f, 4.3556675e-36f));
        player.AddPosition(3000, new Vector3(float.NaN, 0, 0));
        player.AddPosition(4000, new Vector3(0, float.PositiveInfinity, 0));

        Assert.AreEqual(1, player.Position.Count);
        Assert.AreEqual(new Vector3(-8230.5f, 2010.2f, 129.07f), player.Position.GetValueAt(5000));
    }

    [Test]
    public void PlacesOnTheAxesAndAtTheEdgesOfAMapAreRecorded()
    {
        Assert.IsTrue(SniffObject.IsPlace(Vector3.Zero));
        Assert.IsTrue(SniffObject.IsPlace(new Vector3(0, -4500.25f, 0.001f)));
        Assert.IsTrue(SniffObject.IsPlace(new Vector3(17066, -17066, -5000)));
        Assert.IsFalse(SniffObject.IsPlace(new Vector3(1e6f, 0, 0)));
    }
}
