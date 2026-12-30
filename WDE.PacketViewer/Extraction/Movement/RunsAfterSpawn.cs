using System.Collections.Generic;
using System.Linq;

namespace WDE.PacketViewer.Extraction.Movement;

/// <summary>Creatures which go somewhere as soon as they appear, e.g. to the front of a battle, and stay there or die.</summary>
internal static class RunsAfterSpawn
{
    private const int LeastRuns = 2;
    /// <summary>With so many of the entry one is enough: they come in waves from several places.</summary>
    private const int LeastOfEntry = 4;
    /// <summary>In percent of those which went anywhere.</summary>
    private const int MostOfEntry = 60;
    /// <summary>In yards.</summary>
    private const float SamePlace = 3;

    /// <param name="units">the same spawn, once for each time it appeared or came into sight</param>
    /// <param name="path">which they walked</param>
    /// <param name="ofEntry">all creatures of the entry</param>
    /// <returns>all of them went that way only once, from the place where they appeared</returns>
    public static bool Are(IReadOnlyList<SniffedObject> units, PatrolPath path, IEnumerable<SniffedObject> ofEntry)
    {
        if (path.Shape != PatrolShape.Partial)
            return false;
        // (who came into sight later was already on its way)
        return units.Count >= LeastRuns && units.All(IsRun) || units.All(u => u.Tracks.Count == 1) && IsUsual(ofEntry);
    }

    /// <param name="ofEntry">all creatures of an entry</param>
    /// <returns>nearly all which go anywhere do it from the place where they appear, once: they come to their places from there</returns>
    public static bool IsUsual(IEnumerable<SniffedObject> ofEntry)
    {
        var (runs, walkers) = (0, 0);
        foreach (var unit in ofEntry)
            if (unit.Tracks.Count > 0 || unit.JumpsAtSpawn)
            {
                walkers++;
                if (IsRun(unit))
                    runs++;
            }
        return runs >= LeastOfEntry && Amounts.IsAtLeast(runs, walkers, MostOfEntry);
    }

    /// <summary>It went away from the place where it appeared, once.</summary>
    public static bool IsRun(SniffedObject unit) => unit.First.Spawned && (unit is { JumpsAtSpawn: true, Tracks: [] } || unit.Tracks is [{ Points: [var start, ..] }] &&
        unit.First.FirstPosition is [var x, var y, var z] && Vector3.Distance(start.Position, new Vector3(x, y, z)) <= SamePlace);
}
