using System;
using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Pools;

namespace WDE.PacketViewer.Extraction;

/// <summary>Finds the spawn of something which seems to have none: it is on the very spot, but in a phase which the player did not have.</summary>
/// <param name="spawnsOf">all of the entry in the database</param>
internal sealed class WrongPhases(Func<SniffedObject, IEnumerable<PlacedSpawn>> spawnsOf)
{
    /// <summary>In yards: another one of the entry stands farther away.</summary>
    private const float SameSpot = 1;

    /// <summary>A spawn can only be moved once: who was seen on the spot in one more phase needs a spawn of its own.</summary>
    private readonly HashSet<(bool IsGameObject, uint Guid)> used = [];

    /// <param name="phase">where it seems to belong</param>
    /// <param name="item">what was seen</param>
    /// <param name="spawn">in another phase</param>
    /// <returns>false = that is no better: for everybody is only right when the player had no phase of his own</returns>
    public static bool CanMoveTo(uint phase, SniffedObject item, PlacedSpawn spawn) => spawn.Phases?.Contains((int)phase) != true &&
        (phase is not (0 or PlayerPhases.Default) || item.PhasesOfPlayer?.All(p => p is 0 or PlayerPhases.Default) == true);

    /// <returns>null = nothing stands there, or the player could see it</returns>
    public PlacedSpawn? Find(SeenPlace place)
    {
        var item = place.Units[0];
        var there = spawnsOf(item).Where(s => s.Map == item.Map && s.Phases is { Count: > 0 } && !used.Contains((item.IsGameObject, s.Guid)) && Vector3.Distance(s.Position, place.Position) <= SameSpot).ToList();
        if (there.Count == 0 || there.Exists(s => item.CanBeIn(s.Phases)))
            return null;
        var spawn = there.MinBy(s => Vector3.Distance(s.Position, place.Position));
        used.Add((item.IsGameObject, spawn.Guid));
        return spawn;
    }
}
