using System;
using System.Numerics;
using System.Runtime.CompilerServices;
using TheMaths;

namespace TheEngine.PhysicsSystem;

/// <summary>A ray in the space of a mesh: one is enough for all the parts of the mesh.</summary>
public readonly struct MeshRay
{
    public readonly Ray Ray;
    /// <summary>The hit which is the nearest to this place (in the world) wins</summary>
    public readonly Vector3 Origin;
    internal readonly Vector3 Position;
    // not normalized: the distance along the ray is then the same here and in the world
    internal readonly Vector3 Direction;
    internal readonly Vector3 Inverse;
    // the volume which the direction and the edges make in the world, also turns the front to the back when the mesh is mirrored
    internal readonly float Volume;
    /// <summary>false = the mesh has no size</summary>
    internal readonly bool HasMesh;

    public MeshRay(in Matrix4x4 localToWorld, in Ray ray, Vector3 origin)
    {
        Ray = ray;
        Origin = origin;
        HasMesh = Matrix4x4.Invert(localToWorld, out var worldToLocal);
        Position = Vector3.Transform(ray.Position, worldToLocal);
        Direction = Vector3.TransformNormal(ray.Direction, worldToLocal);
        Inverse = Vector3.One / Direction;
        Volume = localToWorld.GetDeterminant();
    }
}

/// <summary>
/// Looks for the triangles which a ray hits. The ray is moved to the space of the mesh once instead of moving each
/// triangle to the world, and the triangles which can't be hit are passed over by blocks: neighbours in the index buffer
/// are neighbours in space too, a ray meets only few of the blocks. The blocks of a big mesh (a city) are passed over by
/// groups in the same way.
/// </summary>
internal static class TriangleRaycast
{
    public const int IndicesInBlock = 64 * 3;
    /// <summary>A smaller mesh is looked through faster than its blocks are made</summary>
    public const int MinIndicesForBlocks = IndicesInBlock * 4;
    private const int BlocksInGroup = 32;
    private const float Epsilon = 0.0000001f;

    public struct Block
    {
        public Vector3 Min;
        public Vector3 Max;
    }

    private static int GetBlocksCount(int indicesCount) => (indicesCount + IndicesInBlock - 1) / IndicesInBlock;

    /// <summary>The blocks of an index buffer and, after them, the groups of the blocks</summary>
    public static Block[] BuildBlocks<T>(ReadOnlySpan<Vector3> positions, ReadOnlySpan<T> indices) where T : unmanaged
    {
        int count = GetBlocksCount(indices.Length);
        var blocks = new Block[count + (count + BlocksInGroup - 1) / BlocksInGroup];
        for (int b = 0; b < count; ++b)
        {
            var min = new Vector3(float.MaxValue);
            var max = new Vector3(float.MinValue);
            int end = Math.Min(indices.Length, (b + 1) * IndicesInBlock);
            for (int i = b * IndicesInBlock; i < end; ++i)
            {
                uint index = IndexAt(indices, i);
                if (index >= positions.Length)
                    continue;
                min = Vector3.Min(min, positions[(int)index]);
                max = Vector3.Max(max, positions[(int)index]);
            }
            // a flat block and what the rounding takes away
            var margin = new Vector3(0.001f) + (Vector3.Abs(min) + Vector3.Abs(max)) * 0.000001f;
            blocks[b] = min.X > max.X ? new Block { Min = min, Max = max } : new Block { Min = min - margin, Max = max + margin };
        }
        for (int g = count; g < blocks.Length; ++g)
        {
            var group = new Block { Min = new Vector3(float.MaxValue), Max = new Vector3(float.MinValue) };
            int first = (g - count) * BlocksInGroup;
            for (int b = first; b < Math.Min(count, first + BlocksInGroup); ++b)
            {
                group.Min = Vector3.Min(group.Min, blocks[b].Min);
                group.Max = Vector3.Max(group.Max, blocks[b].Max);
            }
            blocks[g] = group;
        }
        return blocks;
    }

    /// <param name="blocks">of the whole index buffer, null = look at each triangle</param>
    public static bool Raycast<T>(ReadOnlySpan<Vector3> positions, ReadOnlySpan<T> indices, int start, int count, Block[]? blocks,
        in MeshRay meshRay, out Vector3 point) where T : unmanaged
    {
        point = default;
        if (!meshRay.HasMesh)
            return false;
        var (ray, origin, position, direction, inverse, volume) = (meshRay.Ray, meshRay.Origin, meshRay.Position, meshRay.Direction, meshRay.Inverse, meshRay.Volume);
        // the triangles of a block have to be whole
        if (start % 3 != 0)
            blocks = null;

        bool hit = false;
        float nearest = float.MaxValue;
        int end = Math.Min(start + count, indices.Length);
        int blocksCount = GetBlocksCount(indices.Length);
        int enteredGroup = -1;
        int i = start;
        while (i + 2 < end)
        {
            int blockEnd = end;
            if (blocks != null)
            {
                int block = i / IndicesInBlock;
                int group = block / BlocksInGroup;
                if (group != enteredGroup)
                {
                    if (!Meets(in blocks[blocksCount + group], position, direction, inverse))
                    {
                        i = Math.Min(end, (group + 1) * BlocksInGroup * IndicesInBlock);
                        continue;
                    }
                    enteredGroup = group;
                }
                blockEnd = Math.Min(end, (block + 1) * IndicesInBlock);
                if (!Meets(in blocks[block], position, direction, inverse))
                {
                    i = blockEnd;
                    continue;
                }
            }

            for (; i + 2 < blockEnd; i += 3)
            {
                uint a = IndexAt(indices, i), b = IndexAt(indices, i + 1), c = IndexAt(indices, i + 2);
                if (a >= positions.Length || b >= positions.Length || c >= positions.Length)
                    continue;
                var vertex = positions[(int)a];
                var edge1 = positions[(int)b] - vertex;
                var edge2 = positions[(int)c] - vertex;
                var p = Vector3.Cross(direction, edge2);
                float det = Vector3.Dot(edge1, p);
                if (det * volume < Epsilon)
                    continue; // seen from behind or along
                float inverseDet = 1 / det;
                var toRay = position - vertex;
                float u = Vector3.Dot(toRay, p) * inverseDet;
                if (u < 0 || u > 1)
                    continue;
                var q = Vector3.Cross(toRay, edge1);
                float v = Vector3.Dot(direction, q) * inverseDet;
                if (v < 0 || u + v > 1)
                    continue;
                float t = Vector3.Dot(edge2, q) * inverseDet;
                if (t <= Epsilon)
                    continue;
                var found = ray.Position + ray.Direction * t;
                float distance = (origin - found).LengthSquared();
                if (hit && distance >= nearest)
                    continue;
                hit = true;
                nearest = distance;
                point = found;
            }
            if (blocks == null)
                break;
            i = blockEnd;
        }
        return hit;
    }

    private static bool Meets(in Block block, Vector3 position, Vector3 direction, Vector3 inverse) =>
        Meets(block.Min, block.Max, position, direction, inverse);

    /// <summary>Whether a ray goes through a box (or starts in it)</summary>
    /// <param name="inverse">1 / direction</param>
    public static bool Meets(in Vector3 min, in Vector3 max, Vector3 position, Vector3 direction, Vector3 inverse)
    {
        float near = 0, far = float.MaxValue;
        for (int axis = 0; axis < 3; ++axis)
        {
            if (direction[axis] == 0)
            {
                if (position[axis] < min[axis] || position[axis] > max[axis])
                    return false;
                continue;
            }
            float t1 = (min[axis] - position[axis]) * inverse[axis];
            float t2 = (max[axis] - position[axis]) * inverse[axis];
            near = MathF.Max(near, MathF.Min(t1, t2));
            far = MathF.Min(far, MathF.Max(t1, t2));
        }
        // the distances of a far ray are rounded
        return near <= far + MathF.Abs(far) * 0.00001f;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint IndexAt<T>(ReadOnlySpan<T> indices, int i) where T : unmanaged
    {
        if (typeof(T) == typeof(ushort))
            return Unsafe.BitCast<T, ushort>(indices[i]);
        return Unsafe.BitCast<T, uint>(indices[i]);
    }
}
