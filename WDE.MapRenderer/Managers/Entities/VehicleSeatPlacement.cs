using TheMaths;
using WDE.MpqReader.DBC;
using WDE.MpqReader.Structures;

namespace WDE.MapRenderer.Managers.Entities;

/// <summary>Where a vehicle's passenger is drawn: on a point of the vehicle's animated model picked by the seat,
/// so it moves with the animation. The offset the server sends plays no part in it.</summary>
public static class VehicleSeatPlacement
{
    // what VehicleSeat.AttachmentID stands for
    private static readonly M2AttachmentType[] SeatPoints =
    {
        M2AttachmentType.Head, M2AttachmentType.Chest, M2AttachmentType.Base,
        M2AttachmentType.SpellLeftHand, M2AttachmentType.SpellRightHand, M2AttachmentType.Breath,
        M2AttachmentType.Special1, M2AttachmentType.Special2, M2AttachmentType.Special3,
        M2AttachmentType.ChestBloodFront, M2AttachmentType.ChestBloodBack,
        M2AttachmentType.SpellHandOmni, M2AttachmentType.SpellHandDirected,
        M2AttachmentType.VehicleSeat1, M2AttachmentType.VehicleSeat2, M2AttachmentType.VehicleSeat3,
        M2AttachmentType.VehicleSeat4, M2AttachmentType.VehicleSeat5, M2AttachmentType.VehicleSeat6,
        M2AttachmentType.VehicleSeat7, M2AttachmentType.VehicleSeat8, M2AttachmentType.Shield
    };

    public static M2AttachmentType? GetSeatPoint(int seatAttachmentId)
    {
        return (uint)seatAttachmentId < (uint)SeatPoints.Length ? SeatPoints[seatAttachmentId] : null;
    }

    /// <param name="facing">facing of the passenger relative to the vehicle</param>
    /// <param name="seat">the seat of the vehicle</param>
    /// <param name="vehicle">what is ridden</param>
    /// <param name="passenger">who sits there</param>
    public static Matrix Compute(in VehicleSeat seat, CreatureInstance vehicle, CreatureInstance passenger, float facing) =>
        ComputeOnModel(in seat, vehicle.LocalToWorld, vehicle.masterAnimation, passenger.masterAnimation.Model, passenger.BaseScale, facing);

    /// <param name="vehicleWorld">where the vehicle is in the world</param>
    /// <param name="vehicleAnimation">the pose of the vehicle</param>
    /// <param name="passenger">model of who sits there</param>
    /// <param name="passengerScale">size of the passenger when it stands on its own</param>
    /// <param name="seat">the seat of the vehicle</param>
    /// <param name="facing">facing of the passenger relative to the vehicle</param>
    public static Matrix ComputeOnModel(in VehicleSeat seat, in Matrix vehicleWorld, M2AnimationComponentData vehicleAnimation, M2 passenger, float passengerScale, float facing)
    {
        Matrix? seatPoint = null;
        if (GetSeatPoint(seat.AttachmentId) is { } point &&
            TryFindAttachment(vehicleAnimation.Model, (int)point, out var bone, out var position))
        {
            var bones = vehicleAnimation._boneCache;
            var local = Matrix.CreateTranslation(position);
            if (bones != null && bone >= 0 && bone < bones.Length)
                local *= bones[bone];
            seatPoint = local * vehicleWorld;
        }

        Vector3 anchor = default;
        if (TryFindAttachment(passenger, seat.PassengerAttachmentId, out _, out var anchorPosition))
            anchor = anchorPosition;
        return Compute(in seat, in vehicleWorld, seatPoint, anchor, passengerScale, facing);
    }

    /// <param name="seatPoint">model to world matrix of the seat's point, null when the model does not have it</param>
    /// <param name="anchor">point of the passenger's model which goes on the seat</param>
    /// <param name="seat">the seat of the vehicle</param>
    /// <param name="vehicleWorld">where the vehicle is in the world</param>
    /// <param name="passengerScale">size of the passenger when it stands on its own</param>
    /// <param name="facing">which way the passenger looks, relative to the seat</param>
    public static Matrix Compute(in VehicleSeat seat, in Matrix vehicleWorld, Matrix? seatPoint, Vector3 anchor,
        float passengerScale, float facing)
    {
        var vehicleScale = AxisLength(in vehicleWorld);
        Matrix parent;
        float ownScale, offsetScale;
        if (seatPoint is { } point)
        {
            // the point scales what is put on it, but a passenger keeps its size on a big vehicle
            var pointScale = AxisLength(in point);
            parent = point;
            ownScale = pointScale > 0.0001f ? passengerScale / pointScale : passengerScale;
            offsetScale = 1;
        }
        else
        {
            parent = vehicleScale > 0.0001f ? Matrix.CreateScale(1 / vehicleScale) * vehicleWorld : vehicleWorld;
            ownScale = passengerScale;
            offsetScale = vehicleScale;
        }

        var local = Matrix.CreateScale(ownScale) *
                    Matrix.CreateRotationY(seat.PassengerPitch) *
                    Matrix.CreateRotationX(seat.PassengerRoll) *
                    Matrix.CreateRotationZ(facing - seat.PassengerYaw);
        local.Translation = seat.AttachmentOffset * offsetScale - Vector3.TransformNormal(anchor, local);
        return local * parent;
    }

    private static float AxisLength(in Matrix matrix) => new Vector3(matrix.M11, matrix.M12, matrix.M13).Length();

    private static bool TryFindAttachment(M2 model, int id, out int bone, out Vector3 position)
    {
        if (id >= 0)
        {
            for (int i = 0; i < model.attachments.Length; ++i)
            {
                ref readonly var attachment = ref model.attachments[i];
                if ((int)attachment.id == id)
                {
                    bone = attachment.bone;
                    position = attachment.position;
                    return true;
                }
            }
        }
        bone = -1;
        position = default;
        return false;
    }
}
