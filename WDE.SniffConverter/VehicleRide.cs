using WDE.PacketViewer.Processing.Processors;
using WowPacketParser.Proto;

namespace WDE.SniffRenderer.Rendering;

/// <summary>The last time a unit got on, off or changed its seat. No vehicle = the ground.</summary>
public readonly record struct VehicleRideChange(long Time, (UniversalGuid Vehicle, int Seat, Vector4 Offset) From, (UniversalGuid Vehicle, int Seat, Vector4 Offset) To)
{
    /// <summary>The change which is not older than <paramref name="maxAge"/>, null when there was none or the unit
    /// showed up already sitting.</summary>
    public static VehicleRideChange? Find(SniffObject obj, long time, long maxAge)
    {
        var rides = obj.Vehicle;
        int index = rides.GetIndexAt(time);
        // the offset of a passenger can change without a change of the seat
        for (; index > 0; --index)
        {
            var (since, current) = rides.GetEntry(index);
            if (time - since > maxAge)
                return null;
            var previous = rides.GetEntry(index - 1).Value;
            if (previous.Vehicle == current.Vehicle && previous.Seat == current.Seat)
                continue;
            int exists = obj.Exists.GetIndexAt(since - 1);
            if (exists < 0 || !obj.Exists.GetEntry(exists).Value || obj.Exists.GetEntry(obj.Exists.GetIndexAt(since)).Time == since)
                return null;
            return new VehicleRideChange(since, previous, current);
        }
        return null;
    }
}
