using System;
using System.Collections.Generic;
using System.Linq;
using WDE.Common.Database;

namespace WDE.PacketViewer.Extraction.Formations;

/// <summary>The shape of CMaNGOS which is the most like the places where the followers were seen.</summary>
/// <param name="Shape">of the formation</param>
/// <param name="Spread">whole yards: the column has no decimals</param>
/// <param name="Slots">the followers, the first one is in slot 1</param>
/// <param name="WorstYards">how far a follower is at most from where it was seen</param>
public sealed record FormationLayout(FormationShape Shape, int Spread, IReadOnlyList<uint> Slots, float WorstYards)
{
    private const int MaxSpread = 15;

    /// <summary>The random one is left out: its places depend on how wide the creatures are.</summary>
    private static readonly FormationShape[] Lines = [FormationShape.Formation1, FormationShape.Formation2, FormationShape.Formation3];
    /// <summary>With fewer followers they are only a line which is not straight.</summary>
    private static readonly FormationShape[] Circles = [FormationShape.Formation4, FormationShape.Formation5, FormationShape.Formation6];
    private const int LeastInCircle = 3;

    public static FormationLayout Of(IReadOnlyList<Follower> followers) =>
        (from shape in followers.Count < LeastInCircle ? Lines : [.. Lines, .. Circles] from spread in Enumerable.Range(1, MaxSpread) select Fit(followers, shape, spread)).MinBy(layout => layout.WorstYards)!;

    /// <summary>Gives each slot the follower which is the closest to it.</summary>
    private static FormationLayout Fit(IReadOnlyList<Follower> followers, FormationShape shape, int spread)
    {
        var left = followers.ToList();
        var slots = new List<uint>(followers.Count);
        float worst = 0;
        for (int slot = 1; slot <= followers.Count; ++slot)
        {
            var (angle, distance) = SpawnGroupFormationMath.FollowerOffset(shape, slot, followers.Count, spread);
            var (sin, cos) = MathF.SinCos(angle);
            var place = new FormationOffset(cos * distance, sin * distance);
            var closest = left.MinBy(f => (f.Offset - place).Yards);
            left.Remove(closest);
            slots.Add(closest.Unit);
            worst = MathF.Max(worst, (closest.Offset - place).Yards);
        }
        return new FormationLayout(shape, spread, slots, worst);
    }
}
