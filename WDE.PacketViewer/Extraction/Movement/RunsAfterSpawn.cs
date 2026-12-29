using System.Collections.Generic;

namespace WDE.PacketViewer.Extraction.Movement;

/// <summary>Creatures which go somewhere as soon as they appear, e.g. to the front of a battle, and stay there or die.</summary>
internal static class RunsAfterSpawn
{
    private const int LeastRuns = 2;
    /// <summary>In yards.</summary>
    private const float SamePlace = 3;

    /// <param name="units">the same spawn, once for each time it appeared or came into sight</param>
    /// <param name="path">which they walked</param>
    /// <returns>all of them went that way only once, from the place where they appeared</returns>
    public static bool Are(IReadOnlyList<SniffedObject> units, PatrolPath path)
    {
        if (path.Shape != PatrolShape.Partial || units.Count < LeastRuns)
            return false;
        foreach (var unit in units)
            if (!unit.First.Spawned || unit.Tracks is not [{ Points: [var start, ..] }] || unit.First.FirstPosition is not [var x, var y, var z] || Vector3.Distance(start.Position, new Vector3(x, y, z)) > SamePlace)
                return false;
        return true;
    }
}
