using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.CoreVersion;
using WDE.Common.Database;
using WDE.Common.Managers;
using WDE.SmartScriptEditor.Models;

namespace WDE.SmartScriptEditor.Inspections.Database;

/// <summary>The inspections don't look into the database: a script can start a path which does not exist, or wait for a
/// point which it does not have, and nothing happens in the game.</summary>
internal static class PathsInspection
{
    private const int ActionPathStart = 53;
    private const int EventPointReached = 40, EventPathEnded = 58;
    private const int StartPathParameter = 1;
    private const int EventPointParameter = 0, EventPathParameter = 1;

    /// <param name="script">to check</param>
    /// <param name="database">with the paths</param>
    /// <param name="features">where the core looks for them, and what is any point</param>
    /// <param name="newPaths">not in the database yet: path, its last point</param>
    public static async Task<IReadOnlyList<IInspectionResult>> Inspect(SmartScript script, IDatabaseProvider database, ISmartScriptFeatures features, IReadOnlyDictionary<uint, uint>? newPaths)
    {
        var problems = new List<IInspectionResult>();
        var lastPoints = new Dictionary<uint, uint?>();

        async Task<uint?> LastPointOf(uint path)
        {
            if (lastPoints.TryGetValue(path, out var known))
                return known;
            if (newPaths != null && newPaths.TryGetValue(path, out var last))
                return lastPoints[path] = last;
            var points = features.PathTable == WaypointTables.SmartScriptWaypoint
                ? (await database.GetSmartScriptWaypoints(path) ?? []).Select(p => p.PointId).ToList()
                : (await database.GetWaypointData(path) ?? []).Select(p => p.PointId).ToList();
            return lastPoints[path] = points.Count > 0 ? points.Max() : null;
        }

        void Add(int line, string message) => problems.Add(new InspectionResult { Severity = DiagnosticSeverity.Warning, Line = line, Message = message });

        var started = new HashSet<uint>();
        foreach (var action in script.Events.SelectMany(e => e.Actions).Where(a => a.Id == ActionPathStart).ToList())
            if (action.GetParameter(StartPathParameter).Value is > 0 and <= uint.MaxValue and var path)
            {
                started.Add((uint)path);
                if (await LastPointOf((uint)path) == null)
                    Add(action.VirtualLineId, $"The path {path} has no points in the database: the creature will not move.");
            }

        foreach (var e in script.Events.Where(e => e.Id is EventPointReached or EventPathEnded).ToList())
        {
            var (point, path) = (e.GetParameter(EventPointParameter).Value, e.GetParameter(EventPathParameter).Value);
            // without a path it is for all the paths of the script. Its timed lists can start others, which are not known here
            IReadOnlyCollection<uint> paths = path is > 0 and <= uint.MaxValue ? [(uint)path] : started;
            if (point < 0 || point == features.AnyPathPoint || paths.Count == 0)
                continue;
            // other cores have 0 for any point
            if (point == 0)
            {
                if (e.Id == EventPathEnded)
                    Add(e.VirtualLineId, $"The event waits for the point 0, which is not any point in this core (that is {features.AnyPathPoint}): a path does not end there, so it will never happen.");
                continue;
            }
            uint last = 0;
            foreach (var some in paths)
                last = System.Math.Max(last, await LastPointOf(some) ?? 0);
            if (last > 0 && point > last)
                Add(e.VirtualLineId, $"The event waits for the point {point}, but the path {string.Join(", ", paths)} ends at {last}: it will never happen.");
        }
        return problems;
    }
}
