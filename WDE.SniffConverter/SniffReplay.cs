using WDE.Common.Utils;
using WDE.PacketViewer.Processing.Processors;
using WowPacketParser.Proto;

namespace WDE.SniffRenderer.Rendering;

public class SniffReplay
{
    public Dictionary<UniversalGuid, SniffObject> AllObjects { get; init; } = new();
    public long MaxMilliseconds { get; set; }
    public UniversalGuid PlayerGuid { get; set; } = default;
    public TimedValue<List<uint>> Phases { get; init; } = new();
    public TimedValue<int> PacketId { get; init; } = new();
    public TimedValue<PlayerUpdate> PlayerUpdates { get; } = new();
    public TimedValue<SmallList<uint>> PlayerAuras { get; } = new();

    // per-guid movement history from the shared WaypointsProcessor (the same segmentation the 2D
    // "sniff paths" exporter uses: combat-filtered Paths -> Segments -> exact spline points + waits).
    // Source of truth for the 3D "show/import sniffed path" feature.
    public Dictionary<UniversalGuid, IWaypointProcessor.UnitMovementState> Movements { get; set; } = new();
    // 0..1 - how much of the guid's movement looks random (high = pointless to import as a path)
    public Dictionary<UniversalGuid, float> MovementRandomness { get; set; } = new();

    public SniffReplay()
    {
        PlayerUpdates.Add(0, default);
        PlayerAuras.Add(0, default);
    }
}