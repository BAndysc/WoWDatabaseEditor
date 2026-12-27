using System;
using System.Collections.Generic;
using System.Numerics;
using NUnit.Framework;
using WDE.MapRenderer.Managers;

namespace WDE.MapSpawns.Test;

public class SkullShapeTests
{
    // the upper half of a ball, open above the given height
    private static Vector3[] Dome(float radius, float upTo)
    {
        const int rings = 8, sides = 16;
        var result = new List<Vector3>();
        for (int ring = 0; ring < rings; ++ring)
            for (int side = 0; side < sides; ++side)
            {
                Vector3 a = At(ring, side), b = At(ring, side + 1), c = At(ring + 1, side), d = At(ring + 1, side + 1);
                result.AddRange(new[] { a, b, c, b, d, c });
            }
        return result.ToArray();

        Vector3 At(int ring, int side)
        {
            var (up, around) = MathF.SinCos(MathF.Asin(upTo) * ring / rings);
            var (sin, cos) = MathF.SinCos(MathF.Tau * side / sides);
            return new Vector3(around * cos, around * sin, up) * radius;
        }
    }

    [Test]
    public void AWholeHeadNeedsNoCover() => Assert.IsTrue(SkullShape.IsClosed(Dome(1.01f, 1), Dome(1, 1)));

    [Test]
    public void AHeadWithAHoleNeedsIt() => Assert.IsFalse(SkullShape.IsClosed(Dome(1.01f, 1), Dome(1, 0.7f)));

    [Test]
    public void ModelWithoutAFaceNeedsIt() => Assert.IsFalse(SkullShape.IsClosed(Dome(1, 1), ReadOnlySpan<Vector3>.Empty));
}
