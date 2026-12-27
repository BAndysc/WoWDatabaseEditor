using System;
using System.Numerics;
using WDE.MpqReader.DBC;

namespace WDE.MapRenderer.Managers.Effects;

/// <summary>The line which a chain or a beam goes along between its two ends: straight, in an arc, in waves, or
/// jagged as a lightning. From the time alone, so it is the same whenever that moment is shown.</summary>
public static class ChainShape
{
    public const int MaxSegments = 48;
    // how long a jagged chain stays as it is, in seconds
    private const double JumpTime = 0.1;

    public static int CountSegments(in SpellChainEffect chain, float length)
    {
        if (!chain.IsStraight && chain.SegmentLength > 0)
            return Math.Clamp((int)MathF.Ceiling(length / chain.SegmentLength), 8, MaxSegments);
        // the width changes along it
        return chain.IsStraight && chain.Width == chain.EndWidth ? 1 : 8;
    }

    /// <summary>The ends and what is between them: as many points as the segments and one more</summary>
    public static void Build(in SpellChainEffect chain, Vector3 from, Vector3 to, double seconds, Span<Vector3> points)
    {
        int last = points.Length - 1;
        points[0] = from;
        points[last] = to;
        var along = to - from;
        float length = along.Length();
        if (length < 0.001f)
        {
            points.Fill(from);
            return;
        }
        along /= length;
        var side = Vector3.Cross(along, MathF.Abs(along.Z) > 0.99f ? Vector3.UnitX : Vector3.UnitZ);
        side = Vector3.Normalize(side);
        var up = Vector3.Cross(side, along);

        var arc = (side * MathF.Sin(chain.ArcAngle) + up * MathF.Cos(chain.ArcAngle)) * chain.ArcHeight;
        var wave = side * MathF.Sin(chain.WaveAngle) + up * MathF.Cos(chain.WaveAngle);
        float phase = chain.WavePhase - (float)(chain.WaveSpeed * seconds % (2 * Math.PI));
        float jitter = chain.Noise * length + chain.JointOffset;
        int jump = chain.Jumps ? (int)(seconds / JumpTime) : 0;
        for (int i = 1; i < last; ++i)
        {
            float t = i / (float)last;
            float bulge = 1 - 4 * (t - 0.5f) * (t - 0.5f); // nothing at the ends, all of it in the middle
            var point = from + along * (length * t) + arc * bulge;
            float angle = t * chain.WaveFrequency * length + phase;
            if (chain.IsHelix)
                point += (side * MathF.Cos(angle) + up * MathF.Sin(angle)) * (chain.WaveHeight * bulge);
            else
                point += wave * (MathF.Sin(angle) * chain.WaveHeight * bulge);
            if (jitter > 0)
                point += (side * Noise(i, jump, 0) + up * Noise(i, jump, 1)) * jitter;
            points[i] = point;
        }
    }

    /// <summary>-1 .. 1, always the same for the same joint and jump</summary>
    private static float Noise(int joint, int jump, int axis)
    {
        uint h = (uint)joint * 0x9E3779B1u ^ (uint)jump * 0x85EBCA77u ^ (uint)axis * 0xC2B2AE3Du;
        h = (h ^ h >> 15) * 0x2C1B3C6Du;
        h = (h ^ h >> 12) * 0x297A2D39u;
        return ((h ^ h >> 15) & 0xFFFF) / 32767.5f - 1;
    }

    /// <summary>How many times the texture is repeated along the chain</summary>
    public static float TextureRepeats(in SpellChainEffect chain, float length) =>
        chain.TextureLength > 0 ? length / chain.TextureLength : 1;

    /// <summary>How far the texture moved along the chain, a part of the texture</summary>
    public static float TextureOffset(in SpellChainEffect chain, double seconds) => (float)(chain.TextureSpeed * seconds % 1);
}
