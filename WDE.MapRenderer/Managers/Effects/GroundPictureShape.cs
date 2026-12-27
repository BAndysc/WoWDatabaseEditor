using TheMaths;
using WDE.MpqReader.Structures;

namespace WDE.MapRenderer.Managers.Effects;

/// <summary>
/// A flat part of a model which is meant to be painted on the ground under it (puddles, runes, rings of light):
/// where it lies in the space of its bone and how its texture is laid on it.
/// </summary>
public readonly record struct GroundPictureShape(int Bone, Vector3 Center, Vector2 HalfSize, Vector3 U, Vector3 V, bool ClampU, bool ClampV)
{
    private const int ProjectedTexture = 0x4;
    // the texture is not laid flat, a projection from above can't show it
    private const float MaxTextureError = 0.02f;

    /// <summary>null = the part is an ordinary surface</summary>
    public static GroundPictureShape? TryCreate(M2 model, in M2Skin skin, in M2Batch batch)
    {
        if ((batch.flags & ProjectedTexture) == 0 || batch.skinSectionIndex >= skin.SubMeshes.Length || batch.textureCount == 0)
            return null;
        ref readonly var section = ref skin.SubMeshes[batch.skinSectionIndex];
        if (section.vertexCount < 3 || section.vertexStart + section.vertexCount > skin.Vertices.Length)
            return null;

        Span<M2Vertex> vertices = section.vertexCount <= 64 ? stackalloc M2Vertex[section.vertexCount] : new M2Vertex[section.vertexCount];
        for (int i = 0; i < vertices.Length; ++i)
            vertices[i] = model.vertices[skin.Vertices[section.vertexStart + i]];

        bool clampU = true, clampV = true;
        if (batch.textureLookupId < model.texture_lookup_table.Length &&
            model.texture_lookup_table[batch.textureLookupId] is var texture && texture >= 0 && texture < model.textures.Length)
        {
            clampU = (model.textures[texture].flags & M2Texture.Flags.TextureWrapX) == 0;
            clampV = (model.textures[texture].flags & M2Texture.Flags.TextureWrapY) == 0;
        }
        return TryCreate(vertices, clampU, clampV);
    }

    public static GroundPictureShape? TryCreate(ReadOnlySpan<M2Vertex> vertices, bool clampU = true, bool clampV = true)
    {
        var bone = vertices[0].bone_indices.R;
        Vector3 min = new(float.MaxValue), max = new(float.MinValue);
        foreach (ref readonly var vertex in vertices)
        {
            // it moves as one piece only when it hangs on one bone
            if (vertex.bone_indices.R != bone || vertex.bone_weights.R < 250)
                return null;
            min = Vector3.Min(min, vertex.pos);
            max = Vector3.Max(max, vertex.pos);
        }
        var center = (min + max) / 2;
        var half = (max - min) / 2;
        if (half.X < 0.001f || half.Y < 0.001f)
            return null;

        // least squares: texture coordinate = a * x + b * y + c, x and y are -1..1 in the picture
        double xx = 0, xy = 0, yy = 0, x1 = 0, y1 = 0;
        double ux = 0, uy = 0, u1 = 0, vx = 0, vy = 0, v1 = 0;
        foreach (ref readonly var vertex in vertices)
        {
            double x = (vertex.pos.X - center.X) / half.X, y = (vertex.pos.Y - center.Y) / half.Y;
            var uv = vertex.tex_coord1;
            xx += x * x; xy += x * y; yy += y * y; x1 += x; y1 += y;
            ux += x * uv.X; uy += y * uv.X; u1 += uv.X;
            vx += x * uv.Y; vy += y * uv.Y; v1 += uv.Y;
        }
        double n = vertices.Length;
        double determinant = xx * (yy * n - y1 * y1) - xy * (xy * n - y1 * x1) + x1 * (xy * y1 - yy * x1);
        if (Math.Abs(determinant) < 1e-6)
            return null;

        Vector3 Solve(double bx, double by, double b1) => new(
            (float)((bx * (yy * n - y1 * y1) - xy * (by * n - y1 * b1) + x1 * (by * y1 - yy * b1)) / determinant),
            (float)((xx * (by * n - y1 * b1) - bx * (xy * n - y1 * x1) + x1 * (xy * b1 - by * x1)) / determinant),
            (float)((xx * (yy * b1 - by * y1) - xy * (xy * b1 - by * x1) + bx * (xy * y1 - yy * x1)) / determinant));

        var u = Solve(ux, uy, u1);
        var v = Solve(vx, vy, v1);
        foreach (ref readonly var vertex in vertices)
        {
            var place = new Vector3((vertex.pos.X - center.X) / half.X, (vertex.pos.Y - center.Y) / half.Y, 1);
            if (MathF.Abs(Vector3.Dot(u, place) - vertex.tex_coord1.X) > MaxTextureError ||
                MathF.Abs(Vector3.Dot(v, place) - vertex.tex_coord1.Y) > MaxTextureError)
                return null;
        }
        return new GroundPictureShape(bone, center, new Vector2(half.X, half.Y), u, v, clampU, clampV);
    }

    /// <summary>The box the picture is projected in: x and y are the picture, z is up. False when it has no size now.</summary>
    /// <param name="reach">how far above and below the picture the ground may be</param>
    /// <param name="boneToWorld">where the bone of the picture is in the world</param>
    /// <param name="box">the space in which the picture is painted on the ground</param>
    public bool TryGetBox(in Matrix boneToWorld, float reach, out Matrix box)
    {
        box = Matrix.CreateScale(HalfSize.X, HalfSize.Y, 1) * Matrix.CreateTranslation(Center) * boneToWorld;
        var x = new Vector3(box.M11, box.M12, box.M13);
        var y = new Vector3(box.M21, box.M22, box.M23);
        var up = Vector3.Cross(x, y);
        float length = up.Length();
        if (!(length > 0.0001f))
            return false;
        up *= reach / length;
        (box.M31, box.M32, box.M33) = (up.X, up.Y, up.Z);
        return true;
    }

    /// <summary>The texture coordinates after the animation of the texture.</summary>
    public (Vector3 U, Vector3 V) Animate(in Matrix texture) => (
        U * texture.M11 + V * texture.M21 + new Vector3(0, 0, texture.M41),
        U * texture.M12 + V * texture.M22 + new Vector3(0, 0, texture.M42));
}
