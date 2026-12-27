using System.IO.MemoryMappedFiles;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using WDE.MapRenderer.StaticData;

namespace WDE.MapRenderer.Managers.Areas;

/// <summary>Part of a world map object below some position</summary>
public readonly record struct WmoFloor(int WmoId, int NameSet, int GroupId);

[StructLayout(LayoutKind.Sequential)]
internal struct WmoFloorsHeader
{
    public const uint ExpectedMagic = 0x524F4C46; // FLOR
    public const uint ExpectedVersion = 1;

    public uint Magic;
    public uint Version;
    public uint AreasHash;
    public int WmosCount;
    public int GroupsCount;
    public int MapsCount;
    public int PlacementsCount;
    public int TerrainsCount;
    public long DirectoryOffset;
}

[StructLayout(LayoutKind.Sequential)]
internal struct WmoFloorsWmo
{
    public int WmoId;
    public int FirstGroup;
    public int GroupsCount;
}

/// <summary>Vertices are kept as 16 bit fractions of the bounds, triangles in blocks with their own bounds</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct WmoFloorsGroup
{
    public const int TrianglesInBlock = 32;

    public long Offset; // blocks bounds, triangles, vertices
    public Vector3 Min;
    public Vector3 Size;
    public int GroupId;
    public int TrianglesCount;
    public int VerticesCount;
    private int padding;

    public int BlocksCount => (TrianglesCount + TrianglesInBlock - 1) / TrianglesInBlock;
}

[StructLayout(LayoutKind.Sequential)]
internal struct WmoFloorsMap
{
    public int MapId;
    public int FirstPlacement;
    public int PlacementsCount;
    public int FirstTerrain;
    public int TerrainsCount;
}

[StructLayout(LayoutKind.Sequential)]
internal struct WmoFloorsPlacement
{
    public Matrix4x4 WorldToLocal;
    public Vector3 Min;
    public Vector3 Max;
    public int Wmo;
    public int NameSet;
}

/// <summary>One of the 1024x1024 small chunks of a map</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct WmoFloorsTerrain
{
    public long Offset; // heights
    public ulong Holes; // one bit for each of 8x8 squares
    public float MinHeight;
    public float HeightRange;
    public int Key;
    private int padding;

    public static int GetKey(int x, int y) => x * Blocks + y;
    public const int Blocks = Constants.Blocks * Constants.ChunksInBlockX;
}

[StructLayout(LayoutKind.Sequential)]
internal struct UShort3
{
    public ushort X, Y, Z;

    public Vector3 ToVector() => new(X, Y, Z);
}

/// <summary>
/// Floors of the world map objects with areas and the terrain around them, for all maps. The file is memory mapped:
/// only the places somebody asks about are ever read. <see cref="WmoFloorsBuilder"/> makes it from the client files.
/// </summary>
public sealed unsafe class WmoFloorsFile : IDisposable
{
    // creatures and objects are often a bit under the floor
    private const float StartAbove = 0.5f;
    private const float MaxDistance = 2000;

    private readonly MemoryMappedFile file;
    private readonly MemoryMappedViewAccessor view;
    private readonly byte* data;
    private bool isDisposed;

    private readonly WmoFloorsWmo[] wmos;
    private readonly WmoFloorsGroup[] groups;
    private readonly WmoFloorsPlacement[] placements;
    private readonly WmoFloorsTerrain[] terrains;
    private readonly Dictionary<int, WmoFloorsMap> maps = new();

    private WmoFloorsFile(string path, in WmoFloorsHeader header)
    {
        file = MemoryMappedFile.CreateFromFile(path, FileMode.Open, null, 0, MemoryMappedFileAccess.Read);
        view = file.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
        view.SafeMemoryMappedViewHandle.AcquirePointer(ref data);
        data += view.PointerOffset;

        var directory = data + header.DirectoryOffset;
        wmos = Take<WmoFloorsWmo>(ref directory, header.WmosCount);
        groups = Take<WmoFloorsGroup>(ref directory, header.GroupsCount);
        placements = Take<WmoFloorsPlacement>(ref directory, header.PlacementsCount);
        terrains = Take<WmoFloorsTerrain>(ref directory, header.TerrainsCount);
        foreach (var map in Take<WmoFloorsMap>(ref directory, header.MapsCount))
            maps[map.MapId] = map;
    }

    private static T[] Take<T>(ref byte* pointer, int count) where T : unmanaged
    {
        var array = new Span<byte>(pointer, count * sizeof(T));
        pointer += count * sizeof(T);
        return MemoryMarshal.Cast<byte, T>(array).ToArray();
    }

    /// <summary>null when the file doesn't exist, is made by another version or for other areas</summary>
    public static WmoFloorsFile? TryOpen(string path, uint areasHash)
    {
        if (!File.Exists(path))
            return null;

        WmoFloorsHeader header = default;
        using (var stream = File.OpenRead(path))
        {
            var bytes = MemoryMarshal.AsBytes(new Span<WmoFloorsHeader>(ref header));
            if (stream.ReadAtLeast(bytes, bytes.Length, false) < bytes.Length)
                return null;

            long directorySize = (long)header.WmosCount * sizeof(WmoFloorsWmo) +
                                 (long)header.GroupsCount * sizeof(WmoFloorsGroup) +
                                 (long)header.PlacementsCount * sizeof(WmoFloorsPlacement) +
                                 (long)header.TerrainsCount * sizeof(WmoFloorsTerrain) +
                                 (long)header.MapsCount * sizeof(WmoFloorsMap);
            if (header.Magic != WmoFloorsHeader.ExpectedMagic ||
                header.Version != WmoFloorsHeader.ExpectedVersion ||
                header.AreasHash != areasHash ||
                header.DirectoryOffset + directorySize != stream.Length)
                return null;
        }

        return new WmoFloorsFile(path, header);
    }

    /// <summary>Finds what is under the position: false when it is the terrain or nothing known</summary>
    public bool TryGetFloor(int mapId, Vector3 position, out WmoFloor floor)
    {
        floor = default;
        // other threads ask too: the memory has to stay when the file is closed meanwhile
        var memory = view.SafeMemoryMappedViewHandle;
        bool isHeld = false;
        try
        {
            if (memory.IsClosed)
                return false;
            memory.DangerousAddRef(ref isHeld);
            return FindFloor(mapId, position, out floor);
        }
        catch (ObjectDisposedException)
        {
            return false;
        }
        finally
        {
            if (isHeld)
                memory.DangerousRelease();
        }
    }

    private bool FindFloor(int mapId, Vector3 position, out WmoFloor floor)
    {
        floor = default;
        if (!maps.TryGetValue(mapId, out var map))
            return false;

        var start = position with { Z = position.Z + StartAbove };
        float closest = MaxDistance;
        int foundPlacement = -1, foundGroup = -1;

        for (int i = map.FirstPlacement, end = map.FirstPlacement + map.PlacementsCount; i < end; ++i)
        {
            ref readonly var placement = ref placements[i];
            if (start.X < placement.Min.X || start.X > placement.Max.X ||
                start.Y < placement.Min.Y || start.Y > placement.Max.Y ||
                start.Z < placement.Min.Z || start.Z - placement.Max.Z > closest)
                continue;

            // not normalized: distances stay in the units of the world
            var origin = Vector3.Transform(start, placement.WorldToLocal);
            var direction = Vector3.TransformNormal(-Vector3.UnitZ, placement.WorldToLocal);

            ref readonly var wmo = ref wmos[placement.Wmo];
            for (int j = wmo.FirstGroup, lastGroup = wmo.FirstGroup + wmo.GroupsCount; j < lastGroup; ++j)
            {
                if (RayCast(in groups[j], origin, direction, ref closest))
                {
                    foundPlacement = i;
                    foundGroup = j;
                }
            }
        }

        if (foundGroup < 0)
            return false;

        if (TryGetTerrainHeight(in map, position, out var height) && height <= start.Z && start.Z - height < closest)
            return false;

        floor = new WmoFloor(wmos[placements[foundPlacement].Wmo].WmoId, placements[foundPlacement].NameSet, groups[foundGroup].GroupId);
        return true;
    }

    private bool RayCast(in WmoFloorsGroup group, Vector3 origin, Vector3 direction, ref float closest)
    {
        if (!HitsBox(group.Min, group.Min + group.Size, origin, direction, closest))
            return false;

        var scale = group.Size / ushort.MaxValue;
        int blocksCount = group.BlocksCount;
        var blocks = (UShort3*)(data + group.Offset);
        var triangles = blocks + blocksCount * 2;
        var vertices = triangles + group.TrianglesCount;
        bool found = false;

        for (int b = 0; b < blocksCount; ++b)
        {
            if (!HitsBox(group.Min + blocks[b * 2].ToVector() * scale, group.Min + blocks[b * 2 + 1].ToVector() * scale, origin, direction, closest))
                continue;

            int end = Math.Min(group.TrianglesCount, (b + 1) * WmoFloorsGroup.TrianglesInBlock);
            for (int t = b * WmoFloorsGroup.TrianglesInBlock; t < end; ++t)
            {
                var v0 = group.Min + vertices[triangles[t].X].ToVector() * scale;
                var v1 = group.Min + vertices[triangles[t].Y].ToVector() * scale;
                var v2 = group.Min + vertices[triangles[t].Z].ToVector() * scale;
                if (HitsTriangle(v0, v1, v2, origin, direction, out var distance) && distance < closest)
                {
                    closest = distance;
                    found = true;
                }
            }
        }

        return found;
    }

    private static bool HitsBox(Vector3 min, Vector3 max, Vector3 origin, Vector3 direction, float maxDistance)
    {
        // flat floors have flat boxes
        min -= new Vector3(0.01f);
        max += new Vector3(0.01f);
        float near = 0, far = maxDistance;
        for (int axis = 0; axis < 3; ++axis)
        {
            float o = origin[axis], d = direction[axis];
            if (Math.Abs(d) < 1e-6f)
            {
                if (o < min[axis] || o > max[axis])
                    return false;
                continue;
            }

            float a = (min[axis] - o) / d, b = (max[axis] - o) / d;
            near = Math.Max(near, Math.Min(a, b));
            far = Math.Min(far, Math.Max(a, b));
        }

        return near <= far;
    }

    private static bool HitsTriangle(Vector3 v0, Vector3 v1, Vector3 v2, Vector3 origin, Vector3 direction, out float distance)
    {
        distance = 0;
        var edge1 = v1 - v0;
        var edge2 = v2 - v0;
        var p = Vector3.Cross(direction, edge2);
        float determinant = Vector3.Dot(edge1, p);
        if (Math.Abs(determinant) < 1e-7f)
            return false;

        // slightly bigger triangles: no gaps between them
        const float epsilon = 1e-4f;
        var toOrigin = origin - v0;
        float u = Vector3.Dot(toOrigin, p) / determinant;
        if (u < -epsilon || u > 1 + epsilon)
            return false;

        var q = Vector3.Cross(toOrigin, edge1);
        float v = Vector3.Dot(direction, q) / determinant;
        if (v < -epsilon || u + v > 1 + epsilon)
            return false;

        distance = Vector3.Dot(edge2, q) / determinant;
        return distance >= 0;
    }

    private bool TryGetTerrainHeight(in WmoFloorsMap map, Vector3 position, out float height)
    {
        height = 0;
        // rows go along X, columns along Y, both from the biggest coordinate to the smallest
        float x = (Constants.MapSize / 2 - position.X) / Constants.ChunkSize;
        float y = (Constants.MapSize / 2 - position.Y) / Constants.ChunkSize;
        int chunkX = (int)MathF.Floor(x), chunkY = (int)MathF.Floor(y);
        int key = WmoFloorsTerrain.GetKey(chunkX, chunkY);

        int low = map.FirstTerrain, high = map.FirstTerrain + map.TerrainsCount - 1;
        while (low < high)
        {
            int middle = (low + high) / 2;
            if (terrains[middle].Key < key)
                low = middle + 1;
            else
                high = middle;
        }

        if (map.TerrainsCount == 0 || terrains[low].Key != key)
            return false;

        ref readonly var terrain = ref terrains[low];
        float row = (x - chunkX) * 8, column = (y - chunkY) * 8;
        int r = Math.Min((int)row, 7), c = Math.Min((int)column, 7);
        if ((terrain.Holes & (1UL << (r * 8 + c))) != 0)
            return false;

        row -= r;
        column -= c;
        var heights = (ushort*)(data + terrain.Offset);
        // four triangles around the middle vertex
        int corner = r * 17 + c;
        float h00 = heights[corner], h01 = heights[corner + 1], h10 = heights[corner + 17], h11 = heights[corner + 18];
        float middleHeight = heights[corner + 9];
        float result;
        if (row + column < 1)
            result = row < column
                ? h00 + (h01 - h00) * column + (2 * middleHeight - h00 - h01) * row
                : h00 + (h10 - h00) * row + (2 * middleHeight - h00 - h10) * column;
        else
            result = row < column
                ? h11 + (h01 - h11) * (1 - row) + (2 * middleHeight - h11 - h01) * (1 - column)
                : h11 + (h10 - h11) * (1 - column) + (2 * middleHeight - h11 - h10) * (1 - row);

        height = terrain.MinHeight + result / ushort.MaxValue * terrain.HeightRange;
        return true;
    }

    public void Dispose()
    {
        if (isDisposed)
            return;
        isDisposed = true;
        view.SafeMemoryMappedViewHandle.ReleasePointer();
        view.Dispose();
        file.Dispose();
    }
}
