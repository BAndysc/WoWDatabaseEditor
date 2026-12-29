using System;
using System.Collections.Generic;

namespace WDE.PacketViewer.Extraction;

/// <summary>One yard of a map, to find what is at the same spot.</summary>
internal readonly record struct SpotCell(int Map, int X, int Y)
{
    public static SpotCell Of(int map, Vector3 position) => new(map, (int)MathF.Floor(position.X), (int)MathF.Floor(position.Y));

    public IEnumerable<SpotCell> Around()
    {
        for (int x = X - 1; x <= X + 1; ++x)
            for (int y = Y - 1; y <= Y + 1; ++y)
                yield return new SpotCell(Map, x, y);
    }
}
