using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Movement;

/// <summary>Tells when the creature with a path is maybe another one than the spawn which it was taken for.</summary>
internal static class PathOwner
{
    /// <summary>Who stands so long does not walk on a path.</summary>
    private const int StandsSeconds = 60;
    /// <summary>In yards: a spawn stands on its path, or a few steps beside it.</summary>
    private const float BesidePath = 15;

    /// <param name="sniffs">with the creatures</param>
    /// <param name="creatures">all which were seen</param>
    /// <param name="spawn">the guid in the database</param>
    /// <param name="walkers">the ones with the path</param>
    /// <returns>another creature at the place of the spawn, which only stood there. null = there is none</returns>
    public static SniffedObject? WhoStandsThere(IReadOnlyList<SniffEventCollector> sniffs, IEnumerable<SniffedObject> creatures, uint spawn, IReadOnlyCollection<SniffedObject> walkers) =>
        creatures.FirstOrDefault(c => c.DatabaseGuid == spawn && c is { Moves: 0, Position: { } place } && !walkers.Contains(c) && ShortStops.SecondsInSight(sniffs, new SeenPlace(place, [c])) >= StandsSeconds);

    /// <returns>how many yards are between them, null = it is on the path</returns>
    public static float? YardsBeside(PatrolPath path, Vector3 spawn) => path.DistanceTo(spawn) is > BesidePath and var yards ? yards : null;
}
