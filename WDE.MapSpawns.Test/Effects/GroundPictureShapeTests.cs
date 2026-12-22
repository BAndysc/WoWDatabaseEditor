using System;
using System.Numerics;
using NUnit.Framework;
using TheMaths;
using WDE.MapRenderer.Managers.Effects;
using WDE.MpqReader.Structures;

namespace WDE.MapSpawns.Test.Effects;

public class GroundPictureShapeTests
{
    private static M2Vertex Vertex(float x, float y, float u, float v, byte bone = 3, byte weight = 255) => new()
    {
        pos = new Vector3(x, y, 0.1f),
        tex_coord1 = new Vector2(u, v),
        bone_indices = new Color(bone, (byte)0, (byte)0, (byte)0),
        bone_weights = new Color(weight, (byte)0, (byte)0, (byte)0)
    };

    [Test]
    public void TextureIsLaidLikeOnTheModel()
    {
        // turned by 90 degrees and repeated twice
        var shape = GroundPictureShape.TryCreate(new[]
        {
            Vertex(-4, -2, 0, 0), Vertex(4, -2, 0, 2), Vertex(4, 2, 1, 2), Vertex(-4, 2, 1, 0)
        })!.Value;

        Assert.AreEqual(3, shape.Bone);
        Assert.AreEqual(new Vector2(4, 2), shape.HalfSize);
        Assert.AreEqual(0, Vector3.Distance(new Vector3(0, 0.5f, 0.5f), shape.U), 0.0001f);
        Assert.AreEqual(0, Vector3.Distance(new Vector3(1, 0, 1), shape.V), 0.0001f);

        var (u, v) = shape.Animate(Matrix4x4.CreateTranslation(0.25f, 0.5f, 0));
        Assert.AreEqual(0.75f, u.Z, 0.0001f);
        Assert.AreEqual(1.5f, v.Z, 0.0001f);
    }

    [Test]
    public void BoxFollowsTheBoneButNotItsHeight()
    {
        var shape = GroundPictureShape.TryCreate(new[] { Vertex(-4, -2, 0, 0), Vertex(4, -2, 1, 0), Vertex(4, 2, 1, 1), Vertex(-4, 2, 0, 1) })!.Value;
        var world = Matrix4x4.CreateScale(3) * Matrix4x4.CreateTranslation(100, 200, 300);
        Assert.IsTrue(shape.TryGetBox(in world, 2, out var box));
        Assert.AreEqual(12, Vector3.Distance(box.Translation, Vector3.Transform(Vector3.UnitX, box)), 0.001f);
        Assert.AreEqual(2, Vector3.Distance(box.Translation, Vector3.Transform(Vector3.UnitZ, box)), 0.001f);
        Assert.AreEqual(300.3f, box.Translation.Z, 0.001f);

        // effects start with nothing
        var nothing = Matrix4x4.CreateScale(0);
        Assert.IsFalse(shape.TryGetBox(in nothing, 2, out _));
    }

    [Test]
    public void OtherSurfacesStayMeshes()
    {
        // hangs on two bones
        Assert.IsNull(GroundPictureShape.TryCreate(new[] { Vertex(0, 0, 0, 0), Vertex(1, 0, 1, 0), Vertex(0, 1, 0, 1, bone: 4) }));
        Assert.IsNull(GroundPictureShape.TryCreate(new[] { Vertex(0, 0, 0, 0), Vertex(1, 0, 1, 0), Vertex(0, 1, 0, 1, weight: 128) }));
        // the texture is bent
        Assert.IsNull(GroundPictureShape.TryCreate(new[] { Vertex(0, 0, 0, 0), Vertex(1, 0, 1, 0), Vertex(1, 1, 1, 1), Vertex(0, 1, 0.5f, 1) }));
        // standing upright
        Assert.IsNull(GroundPictureShape.TryCreate(new[] { Vertex(0, 0, 0, 0), Vertex(0, 1, 1, 0), Vertex(0, 2, 1, 1) }));
    }
}
