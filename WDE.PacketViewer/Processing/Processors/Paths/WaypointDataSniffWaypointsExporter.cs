using System.Collections.Generic;
using System.Text;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Module.Attributes;
using WDE.QueryGenerators.Base;
using WDE.SqlQueryGenerator;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Processing.Processors.Paths;

/// <summary>Creature movement paths (creature_addon.path_id) in `waypoint_data`. TrinityWrath has no smart script
/// `waypoints` table, so before this it had no SQL export at all; the per-core columns (velocity,
/// smoothTransition on Cata/AzerothCore) come from the IWaypointData query providers.</summary>
[AutoRegister]
[RequiresCore("TrinityWrath", "TrinityCata", "Azeroth")]
public class WaypointDataSniffWaypointsExporter : ISniffWaypointsExporter
{
    private readonly IQueryGenerator<IWaypointData> queryGenerator;

    public WaypointDataSniffWaypointsExporter(IQueryGenerator<IWaypointData> queryGenerator)
    {
        this.queryGenerator = queryGenerator;
    }

    public string Id => "waypoint_data";

    public string Name => "Creature path (`waypoint_data`)";

    public override string ToString() => Name;

    public Task Export(StringBuilder sb, int basePathNum, UniversalGuid guid, IWaypointProcessor.UnitMovementState state, float randomness)
    {
        var q = Queries.BeginTransaction(DataDatabaseType.World);

        // the same numbering as the smart script export: entry (or entry * 100 + base - 1), then entry * 100 + n
        uint pathId = guid.Entry;
        if (basePathNum > 0)
            pathId = (uint)(guid.Entry * 100 + (basePathNum - 1));

        var points = new List<IWaypointData>();
        foreach (var path in state.Paths)
        {
            bool outOfRange = pathId > guid.Entry * 100 + 99;
            if (outOfRange)
                q.StartBlockComment("Those paths are out of range, because a single entry can have up to 100 paths");

            points.Clear();
            uint pointId = 1;
            foreach (var segment in path.Segments)
            {
                for (var index = 0; index < segment.Waypoints.Count; index++)
                {
                    var waypoint = segment.Waypoints[index];
                    points.Add(new SniffedWaypointData
                    {
                        PathId = pathId,
                        PointId = pointId++,
                        X = waypoint.X,
                        Y = waypoint.Y,
                        Z = waypoint.Z,
                        Orientation = index == segment.Waypoints.Count - 1 ? segment.FinalOrientation : null,
                        Delay = index == 0 ? (uint)(segment.Wait?.TotalMilliseconds ?? 0) : 0
                    });
                }
            }

            if (points.Count > 0)
            {
                q.Add(queryGenerator.TryDelete(points[0]));
                q.Add(queryGenerator.TryBulkInsert(points));
            }

            if (outOfRange)
                q.EndBlockComment();

            if (pathId == guid.Entry)
                pathId = guid.Entry * 100;
            else
                pathId++;

            q.BlankLine();
        }

        sb.AppendLine(q.Close().QueryString);
        return Task.CompletedTask;
    }

    private class SniffedWaypointData : IWaypointData
    {
        public uint PathId { get; init; }
        public uint PointId { get; init; }
        public float X { get; init; }
        public float Y { get; init; }
        public float Z { get; init; }
        public float? Orientation { get; init; }
        public float? Velocity => null;
        public uint Delay { get; init; }
        public bool? SmoothTransition => null;
        public int MoveType => 0;
        public int Action => 0;
        public byte ActionChance => 100;

        public UniversalWaypoint ToUniversal() => new()
        {
            PathId = PathId, PointId = PointId, X = X, Y = Y, Z = Z, Orientation = Orientation, Delay = Delay,
            MoveType = MoveType, Action = Action, ActionChance = ActionChance
        };
    }
}
