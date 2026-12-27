using TheMaths;
using WDE.MapRenderer.StaticData;

namespace WDE.MapRenderer.Managers.Clutter;

/// <summary>Always the same numbers for the same place.</summary>
public struct ClutterRandom
{
    private uint state;

    public ClutterRandom(int x, int y)
    {
        state = (uint)x * 73856093u ^ (uint)y * 19349663u;
        // neighbours would start alike
        state = (state ^ state >> 16) * 0x45d9f3bu;
        state = (state ^ state >> 16) * 0x45d9f3bu;
        state ^= state >> 16;
        if (state == 0)
            state = 1;
    }

    /// <summary>[0, 1)</summary>
    public float Next()
    {
        state ^= state << 13;
        state ^= state >> 17;
        state ^= state << 5;
        return (state >> 8) * (1f / (1 << 24));
    }
}

public static class ClutterPlacement
{
    private const int DefaultDensity = 8;
    // the weights should sum up to it, what is missing is shared equally
    private const int TotalWeight = 16;

    /// <summary>Terrain in a square of the height map: four triangles which meet in its middle.</summary>
    /// <param name="row">0-1, along X (down)</param>
    /// <param name="column">0-1, along Y (down)</param>
    /// <param name="topLeft">height of the corner of the square</param>
    /// <param name="topRight">height of the corner of the square</param>
    /// <param name="bottomLeft">height of the corner of the square</param>
    /// <param name="bottomRight">height of the corner of the square</param>
    /// <param name="middle">height of the middle of the square</param>
    /// <param name="normal">which way the ground faces there</param>
    public static float GetHeight(float middle, float topLeft, float topRight, float bottomLeft, float bottomRight, float row, float column, out Vector3 normal)
    {
        float down = row - 0.5f;
        float right = column - 0.5f;
        float perRow, perColumn;
        if (MathF.Abs(right) > MathF.Abs(down))
        {
            var (top, bottom) = right < 0 ? (topLeft, bottomLeft) : (topRight, bottomRight);
            perRow = bottom - top;
            perColumn = ((top + bottom) * 0.5f - middle) * (right < 0 ? -2 : 2);
        }
        else
        {
            var (left, rightCorner) = down < 0 ? (topLeft, topRight) : (bottomLeft, bottomRight);
            perColumn = rightCorner - left;
            perRow = ((left + rightCorner) * 0.5f - middle) * (down < 0 ? -2 : 2);
        }
        normal = Vector3.Normalize(new Vector3(perRow / Constants.UnitSize, perColumn / Constants.UnitSize, 1));
        return middle + perRow * down + perColumn * right;
    }

    public static int GetCount(uint density, float multiplier, float random)
        => (int)((density == 0 ? DefaultDensity : density) * multiplier + random);

    /// <summary>Id of GroundEffectDoodad, 0 = nothing grows here</summary>
    public static uint Pick(ReadOnlySpan<uint> ids, ReadOnlySpan<uint> weights, float random)
    {
        uint sum = 0;
        foreach (var weight in weights)
            sum += weight;
        float rest = sum >= TotalWeight ? 0 : (TotalWeight - sum) / (float)weights.Length;
        random *= Math.Max(sum, TotalWeight);
        for (int i = 0; i < weights.Length; ++i)
        {
            random -= weights[i] + rest;
            if (random < 0)
                return ids[i];
        }
        return ids[^1];
    }
}
