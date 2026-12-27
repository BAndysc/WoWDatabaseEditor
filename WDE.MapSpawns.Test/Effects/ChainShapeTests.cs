using System;
using System.Linq;
using System.Numerics;
using NUnit.Framework;
using WDE.MapRenderer.Managers.Effects;
using WDE.MpqReader.DBC;
using WDE.MpqReader.Structures;

namespace WDE.MapSpawns.Test.Effects;

public class ChainShapeTests
{
    private static readonly Vector3 From = new(10, 20, 5);
    private static readonly Vector3 To = new(30, 20, 5);

    private static SpellChainEffect Chain() => new((uint)1, 0.5f, M2Blend.M2BlendAdd, Vector4.One);

    private static Vector3[] Build(SpellChainEffect chain, double seconds = 0, int segments = 8)
    {
        var points = new Vector3[segments + 1];
        ChainShape.Build(in chain, From, To, seconds, points);
        return points;
    }

    [Test]
    public void StraightChainIsOneQuadUnlessItsWidthChanges()
    {
        Assert.AreEqual(1, ChainShape.CountSegments(Chain(), 20));
        Assert.AreEqual(8, ChainShape.CountSegments(Chain() with { EndWidth = 2 }, 20));
        Assert.AreEqual(20, ChainShape.CountSegments(Chain() with { ArcHeight = 2, SegmentLength = 1 }, 20));
        Assert.AreEqual(ChainShape.MaxSegments, ChainShape.CountSegments(Chain() with { ArcHeight = 2, SegmentLength = 0.01f }, 20));
    }

    [Test]
    public void ArcIsTheHighestInTheMiddle()
    {
        var points = Build(Chain() with { ArcHeight = 3 });
        Assert.AreEqual(From, points[0]);
        Assert.AreEqual(To, points[^1]);
        Assert.AreEqual(8f, points[4].Z, 0.001f);
        Assert.AreEqual(20f, points[4].X, 0.001f);
        Assert.AreEqual(points[2].Z, points[6].Z, 0.001f);
    }

    [Test]
    public void WaveMovesWithTimeAndStaysInItsHeight()
    {
        var chain = Chain() with { WaveHeight = 0.5f, WaveFrequency = 0.6f, WaveSpeed = 5 };
        var now = Build(chain, 1);
        Assert.AreEqual(now, Build(chain, 1));
        Assert.AreNotEqual(now, Build(chain, 1.1));
        Assert.IsTrue(now.All(p => MathF.Abs(p.Z - 5) <= 0.501f && MathF.Abs(p.Y - 20) < 0.001f));
        Assert.IsTrue(Build(chain with { IsHelix = true }, 1).Any(p => MathF.Abs(p.Y - 20) > 0.05f));
    }

    [Test]
    public void OnlyJumpingChainChangesItsJoints()
    {
        var chain = Chain() with { JointOffset = 0.4f };
        Assert.AreEqual(Build(chain, 1), Build(chain, 2));
        Assert.AreNotEqual(Build(chain with { Jumps = true }, 1), Build(chain with { Jumps = true }, 2));
        Assert.AreNotEqual(From + (To - From) / 2, Build(chain, 1)[4]);
    }

    [Test]
    public void VerticalAndEmptyChainsHaveTheirPlace()
    {
        var points = new Vector3[5];
        ChainShape.Build(Chain() with { ArcHeight = 1 }, From, From + Vector3.UnitZ * 10, 0, points);
        Assert.IsTrue(points.All(p => float.IsFinite(p.X) && float.IsFinite(p.Y) && float.IsFinite(p.Z)));
        ChainShape.Build(Chain() with { ArcHeight = 1 }, From, From, 0, points);
        Assert.IsTrue(points.All(p => p == From));
    }

    [Test]
    public void TextureIsStretchedOrRepeated()
    {
        Assert.AreEqual(1f, ChainShape.TextureRepeats(Chain(), 20));
        Assert.AreEqual(10f, ChainShape.TextureRepeats(Chain() with { TextureLength = 2 }, 20));
        Assert.AreEqual(0.5f, ChainShape.TextureOffset(Chain() with { TextureSpeed = 0.5f }, 3), 0.0001f);
    }
}
