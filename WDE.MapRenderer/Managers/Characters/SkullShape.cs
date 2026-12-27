using System.Numerics;
using WDE.MpqReader.Structures;

namespace WDE.MapRenderer.Managers;

/// <summary>Whether the face of a character model goes all around the head, or leaves a hole which the part of the bald closes</summary>
public static class SkullShape
{
    private const int Rays = 128;
    private const float GoldenAngle = 2.39996323f;
    // more of the rays than this get out: a hole, not a seam
    private const float LargestSeam = 0.05f;

    /// <param name="top">triangles (3 corners each) of the part of the bald</param>
    /// <param name="face">triangles of the face</param>
    public static bool IsClosed(ReadOnlySpan<Vector3> top, ReadOnlySpan<Vector3> face)
    {
        if (top.Length < 3)
            return true;
        var center = Vector3.Zero;
        float bottom = float.MaxValue;
        foreach (var corner in top)
        {
            center += corner;
            bottom = MathF.Min(bottom, corner.Z);
        }
        center /= top.Length;
        center.Z = bottom;

        // from the middle of the head to everywhere above it
        int covered = 0, open = 0;
        for (int i = 0; i < Rays; ++i)
        {
            float z = (i + 0.5f) / Rays;
            float radius = MathF.Sqrt(1 - z * z);
            var (sin, cos) = MathF.SinCos(i * GoldenAngle);
            var direction = new Vector3(radius * cos, radius * sin, z);
            if (!HitsAny(center, direction, top))
                continue;
            covered++;
            if (!HitsAny(center, direction, face))
                open++;
        }
        return open <= covered * LargestSeam;
    }

    /// <summary>Triangles of one part of the model</summary>
    public static Vector3[] GetTriangles(M2 model, M2Skin skin, int part)
    {
        var result = new List<Vector3>();
        for (int s = 0; s < skin.SubMeshes.Length; ++s)
        {
            var section = skin.SubMeshes[s];
            if (section.skinSectionId != part)
                continue;
            int start = section.indexStart | (section.Level << 16);
            for (int i = 0; i < section.indexCount; ++i)
                result.Add(model.vertices[skin.Vertices[skin.Indices[start + i]]].pos);
        }
        return result.ToArray();
    }

    private static bool HitsAny(Vector3 origin, Vector3 direction, ReadOnlySpan<Vector3> triangles)
    {
        for (int i = 0; i + 2 < triangles.Length; i += 3)
        {
            var edge1 = triangles[i + 1] - triangles[i];
            var edge2 = triangles[i + 2] - triangles[i];
            var h = Vector3.Cross(direction, edge2);
            float determinant = Vector3.Dot(edge1, h);
            if (MathF.Abs(determinant) < 1e-12f)
                continue;
            var toOrigin = origin - triangles[i];
            float u = Vector3.Dot(toOrigin, h) / determinant;
            if (u is < -0.001f or > 1.001f)
                continue;
            var q = Vector3.Cross(toOrigin, edge1);
            float v = Vector3.Dot(direction, q) / determinant;
            if (v < -0.001f || u + v > 1.001f)
                continue;
            if (Vector3.Dot(edge2, q) / determinant > 0)
                return true;
        }
        return false;
    }
}
