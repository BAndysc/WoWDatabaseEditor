using System;
using System.Numerics;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.DBC;
using WDE.Common.MPQ;
using WDE.MapRenderer.Managers.Entities;
using WDE.MpqReader.DBC;
using WDE.MpqReader.Structures;

namespace WDE.MapSpawns.Test;

public class VehicleSeatPlacementTests
{
    private static VehicleSeat Seat(Vector3 offset = default, float yaw = 0, float pitch = 0, float roll = 0)
    {
        var row = Substitute.For<IDbcIterator>();
        row.GetInt(2).Returns(13);
        row.GetFloat(3).Returns(offset.X);
        row.GetFloat(4).Returns(offset.Y);
        row.GetFloat(5).Returns(offset.Z);
        row.GetFloat(29).Returns(yaw);
        row.GetFloat(30).Returns(pitch);
        row.GetFloat(31).Returns(roll);
        return new VehicleSeat(row, GameFilesVersion.Cataclysm_4_3_4);
    }

    private static void AssertNear(Vector3 expected, Vector3 actual)
    {
        Assert.Less((expected - actual).Length(), 0.001f, $"expected {expected}, was {actual}");
    }

    [Test]
    public void SeatIdsAreNotModelAttachmentIds()
    {
        Assert.AreEqual(M2AttachmentType.Head, VehicleSeatPlacement.GetSeatPoint(0));
        Assert.AreEqual(M2AttachmentType.VehicleSeat1, VehicleSeatPlacement.GetSeatPoint(13));
        Assert.AreEqual(M2AttachmentType.VehicleSeat8, VehicleSeatPlacement.GetSeatPoint(20));
        Assert.AreEqual(M2AttachmentType.Shield, VehicleSeatPlacement.GetSeatPoint(21));
        Assert.IsNull(VehicleSeatPlacement.GetSeatPoint(-1));
        Assert.IsNull(VehicleSeatPlacement.GetSeatPoint(22));
    }

    [Test]
    public void SitsOnSeatPointAndKeepsItsOwnSize()
    {
        // a vehicle drawn 4x as big, turned left, with the point 2 above its origin
        var vehicle = Matrix4x4.CreateScale(4) * Matrix4x4.CreateRotationZ(MathF.PI / 2) * Matrix4x4.CreateTranslation(100, 200, 10);
        var point = Matrix4x4.CreateTranslation(0, 0, 2) * vehicle;
        var seat = Seat(new Vector3(1, 0, 0));

        var result = VehicleSeatPlacement.Compute(in seat, in vehicle, point, default, 1.5f, 0);

        // the seat's offset is in the scaled space of the point: 1 forward = 4 yards along +Y
        AssertNear(new Vector3(100, 204, 18), result.Translation);
        // forward of the passenger is forward of the vehicle
        AssertNear(new Vector3(0, 1.5f, 0), Vector3.TransformNormal(Vector3.UnitX, result));
    }

    [Test]
    public void WithoutSeatPointIsOffsetFromVehicleOrigin()
    {
        var vehicle = Matrix4x4.CreateScale(2) * Matrix4x4.CreateRotationZ(MathF.PI / 2) * Matrix4x4.CreateTranslation(100, 200, 10);
        var seat = Seat(new Vector3(1, 0, 3));

        var result = VehicleSeatPlacement.Compute(in seat, in vehicle, null, default, 1, 0);

        AssertNear(new Vector3(100, 202, 16), result.Translation);
        AssertNear(Vector3.UnitY, Vector3.TransformNormal(Vector3.UnitX, result));
    }

    [Test]
    public void PassengerPointIsPutOnTheSeat()
    {
        var vehicle = Matrix4x4.CreateTranslation(10, 0, 0);
        var seat = Seat(new Vector3(0, 0, 1), yaw: 0.7f, pitch: 0.3f, roll: -0.4f);
        var anchor = new Vector3(0.2f, 0.1f, 0.9f);

        var result = VehicleSeatPlacement.Compute(in seat, in vehicle, vehicle, anchor, 2, 1.1f);

        AssertNear(new Vector3(10, 0, 1), Vector3.Transform(anchor, result));
    }

    [Test]
    public void SeatYawTurnsAgainstFacing()
    {
        var vehicle = Matrix4x4.Identity;
        var seat = Seat(yaw: MathF.PI / 2);

        var result = VehicleSeatPlacement.Compute(in seat, in vehicle, vehicle, default, 1, MathF.PI);

        AssertNear(Vector3.UnitY, Vector3.TransformNormal(Vector3.UnitX, result));
    }
}
