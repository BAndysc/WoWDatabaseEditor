using System;
using System.Collections.Generic;
using System.Linq;

namespace WDE.PacketViewer.Extraction;

/// <summary>Tells that a script draws what a creature looks like each time it spawns: then it says nothing about the spot on which it was seen.</summary>
internal static class RandomStates
{
    /// <summary>One can be a coincidence, e.g. another step of a quest.</summary>
    private const int MinSpots = 2;
    /// <summary>In percent, of the spots on which several were seen.</summary>
    private const int Usually = 50;

    /// <param name="units">creatures of one entry</param>
    /// <param name="unitOf">the creature</param>
    /// <param name="stateOf">what can be random</param>
    /// <returns>those which came later to the same spots had another state</returns>
    public static bool AreRandom<T, TState>(IEnumerable<T> units, Func<T, SniffedObject> unitOf, Func<T, TState> stateOf)
    {
        int spots = 0, changing = 0;
        foreach (var ofSpot in units.Where(u => unitOf(u).Position != null).GroupBy(u => (unitOf(u).Map, Rounded(unitOf(u).Position!.Value))))
        {
            if (ofSpot.Select(u => unitOf(u).Guid).Distinct().Count() < 2)
                continue;
            ++spots;
            if (ofSpot.Select(stateOf).Distinct().Count() > 1)
                ++changing;
        }
        return changing >= MinSpots && Amounts.IsAtLeast(changing, spots, Usually);
    }

    /// <summary>The server sends the exact position of the spawn each time.</summary>
    private static Vector3 Rounded(Vector3 position) => new(MathF.Round(position.X, 1), MathF.Round(position.Y, 1), MathF.Round(position.Z, 1));
}
