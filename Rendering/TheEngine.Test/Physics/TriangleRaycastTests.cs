using System;
using System.Numerics;
using NUnit.Framework;
using TheEngine.PhysicsSystem;
using TheMaths;

namespace TheEngine.Test.Raycasts;

public class TriangleRaycastTests
{
    private const int Size = 40;
    private Vector3[] positions = null!;
    private ushort[] indices = null!;

    [SetUp]
    public void Setup()
    {
        // hills with a second floor under them
        positions = new Vector3[(Size + 1) * (Size + 1) * 2];
        indices = new ushort[Size * Size * 6 * 2];
        int written = 0;
        for (int floor = 0; floor < 2; ++floor)
        {
            int first = floor * (Size + 1) * (Size + 1);
            for (int y = 0; y <= Size; ++y)
                for (int x = 0; x <= Size; ++x)
                    positions[first + y * (Size + 1) + x] = new Vector3(x, y, MathF.Sin(x * 0.7f) * MathF.Cos(y * 0.4f) * 2 - floor * 10);
            for (int y = 0; y < Size; ++y)
            {
                for (int x = 0; x < Size; ++x)
                {
                    int a = first + y * (Size + 1) + x, b = a + 1, c = a + Size + 1, d = c + 1;
                    foreach (var index in new[] { a, b, d, a, d, c })
                        indices[written++] = (ushort)index;
                }
            }
        }
    }

    private bool Cast(in Matrix4x4 localToWorld, in Ray ray, Vector3 origin, bool useBlocks, out Vector3 point, int start = 0, int? count = null) =>
        TriangleRaycast.Raycast<ushort>(positions, indices, start, count ?? indices.Length,
            useBlocks ? TriangleRaycast.BuildBlocks<ushort>(positions, indices) : null, new MeshRay(in localToWorld, in ray, origin), out point);

    // each triangle moved to the world
    private bool CastSlowly(in Matrix4x4 localToWorld, in Ray ray, Vector3 origin, out Vector3 point)
    {
        point = default;
        float nearest = float.MaxValue;
        for (int i = 0; i < indices.Length; i += 3)
        {
            if (!global::TheEngine.PhysicsSystem.Physics.RayIntersectsTriangleOnlyFront(in ray, Vector3.Transform(positions[indices[i]], localToWorld),
                    Vector3.Transform(positions[indices[i + 1]], localToWorld), Vector3.Transform(positions[indices[i + 2]], localToWorld), out var hit))
                continue;
            if ((hit - origin).LengthSquared() >= nearest)
                continue;
            nearest = (hit - origin).LengthSquared();
            point = hit;
        }
        return nearest < float.MaxValue;
    }

    [TestCase(1, false)]
    [TestCase(0.02f, false)]
    [TestCase(3, true)]
    public void FindsTheSameAsLookingAtEachTriangleInTheWorld(float scale, bool mirrored)
    {
        var random = new Random(7);
        var localToWorld = Matrix4x4.CreateScale(mirrored ? -scale : scale, scale, scale) * Matrix4x4.CreateFromYawPitchRoll(0.3f, -0.2f, 1.1f) *
                           Matrix4x4.CreateTranslation(1200, -800, 90);
        int hits = 0, different = 0;
        for (int i = 0; i < 1000; ++i)
        {
            var target = Vector3.Transform(new Vector3(random.NextSingle() * Size, random.NextSingle() * Size, -5), localToWorld);
            var from = target + new Vector3(random.NextSingle() - 0.5f, random.NextSingle() - 0.5f, mirrored ? -1.5f : 1.5f) * 60 * scale; // the front of a mirrored mesh is on its other side
            var ray = new Ray(from, Vector3.Normalize(target - from));
            var expected = CastSlowly(in localToWorld, in ray, target, out var expectedPoint);
            var found = Cast(in localToWorld, in ray, target, true, out var point);
            Assert.AreEqual(Cast(in localToWorld, in ray, target, false, out var pointWithoutBlocks), found);
            Assert.AreEqual(pointWithoutBlocks, point);
            if (expected)
                hits++;
            // a ray can go exactly through an edge
            if (expected != found || (expected && Vector3.Distance(expectedPoint, point) > 0.02f * Math.Max(1, scale)))
                different++;
        }
        Assert.Greater(hits, 500);
        Assert.LessOrEqual(different, 5);
    }

    [Test]
    public void TheFloorNearestToTheOriginIsTaken()
    {
        var ray = new Ray(new Vector3(10.3f, 10.2f, 4000), new Vector3(0, 0, -1));
        Assert.IsTrue(Cast(Matrix4x4.Identity, in ray, new Vector3(10.3f, 10.2f, 0), true, out var upper));
        Assert.IsTrue(Cast(Matrix4x4.Identity, in ray, new Vector3(10.3f, 10.2f, -11), true, out var lower));
        Assert.AreEqual(10, upper.Z - lower.Z, 0.01f);
        // only the triangles of the submesh
        Assert.IsTrue(Cast(Matrix4x4.Identity, in ray, new Vector3(10.3f, 10.2f, 0), true, out var second, indices.Length / 2, indices.Length / 2));
        Assert.AreEqual(lower, second);
    }

    [Test]
    public void NothingIsHitFromBehindNextToOrInAMeshWithoutSize()
    {
        var origin = new Vector3(10.3f, 10.2f, 0);
        Assert.IsFalse(Cast(Matrix4x4.Identity, new Ray(new Vector3(10.3f, 10.2f, -4000), Vector3.UnitZ), origin, true, out _));
        Assert.IsFalse(Cast(Matrix4x4.Identity, new Ray(new Vector3(-3, 10.2f, 4000), -Vector3.UnitZ), origin, true, out _));
        Assert.IsFalse(Cast(Matrix4x4.CreateScale(0), new Ray(new Vector3(10.3f, 10.2f, 4000), -Vector3.UnitZ), origin, true, out _));
    }
}
