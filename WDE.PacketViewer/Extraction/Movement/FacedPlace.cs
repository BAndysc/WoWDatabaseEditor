using System;
using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Verification;

namespace WDE.PacketViewer.Extraction.Movement;

/// <summary>Creatures come to something which the client never knew, and turn to it. All of them stop at the same distance: from two sides the place can be told.</summary>
public static class FacedPlace
{
    /// <summary>In yards.</summary>
    private const float Farthest = 5, SamePlace = 0.3f;
    /// <summary>With less the directions are the same, and the distance is not known.</summary>
    private const double LeastSpread = 1e-4;

    /// <param name="At">where the creature stands</param>
    /// <param name="Facing">in radians</param>
    public readonly record struct Look(ScenePosition At, float Facing)
    {
        public (float X, float Y) Direction => (MathF.Cos(Facing), MathF.Sin(Facing));
        public ScenePosition Ahead(float yards) => new(At.X + yards * Direction.X, At.Y + yards * Direction.Y, At.Z);
    }

    /// <summary>How far away from the things they stop.</summary>
    /// <param name="looks">for each of the things</param>
    /// <returns>null = nobody came from another side, or it is no distance which fits to all</returns>
    public static float? YardsOf(IEnumerable<IReadOnlyList<Look>> looks)
    {
        var groups = looks.Where(l => l.Count > 1).ToList();
        double together = 0, spread = 0;
        foreach (var group in groups)
        {
            var (x, y) = (group.Average(l => (double)l.At.X), group.Average(l => (double)l.At.Y));
            var (dx, dy) = (group.Average(l => (double)l.Direction.X), group.Average(l => (double)l.Direction.Y));
            foreach (var look in group)
            {
                var (toX, toY) = (look.Direction.X - dx, look.Direction.Y - dy);
                together += (look.At.X - x) * toX + (look.At.Y - y) * toY;
                spread += toX * toX + toY * toY;
            }
        }
        if (spread < LeastSpread)
            return null;
        var yards = (float)(-together / spread);
        return yards is >= 0 and <= Farthest && groups.TrueForAll(g => PlaceOf(g, yards) != null) ? yards : null;
    }

    /// <returns>null = they look at different places</returns>
    public static ScenePosition? PlaceOf(IReadOnlyList<Look> looks, float yards)
    {
        var places = looks.Select(l => l.Ahead(yards)).ToList();
        ScenePosition middle = new(places.Average(p => p.X), places.Average(p => p.Y), places.Average(p => p.Z));
        return places.TrueForAll(p => MathF.Abs(p.X - middle.X) <= SamePlace && MathF.Abs(p.Y - middle.Y) <= SamePlace) ? middle : null;
    }
}
