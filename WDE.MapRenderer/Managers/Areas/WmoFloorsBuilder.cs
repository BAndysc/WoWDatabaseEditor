using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using TheMaths;
using WDE.MapRenderer.StaticData;
using WDE.MpqReader;
using WDE.MpqReader.DBC;
using WDE.MpqReader.Structures;

namespace WDE.MapRenderer.Managers.Areas;

/// <summary>
/// Makes <see cref="WmoFloorsFile"/>: collects world map objects of all maps, keeps triangles of those with areas (and
/// of the objects standing in them) and heights of the terrain around. Reads the files directly, the usual readers
/// decode much more than it needs.
/// </summary>
public sealed class WmoFloorsBuilder
{
    private const int MaxThreads = 4;

    private readonly Func<string, PooledArray<byte>?> readFile;
    private readonly WmoAreaTableStore areas;
    private readonly CancellationToken cancel;

    private readonly Dictionary<string, WmoRoot?> roots = new();
    private readonly List<MapObjects> maps = new();

    private readonly List<WmoFloorsWmo> outWmos = new();
    private readonly List<WmoFloorsGroup> outGroups = new();
    private readonly List<WmoFloorsPlacement> outPlacements = new();
    private readonly List<WmoFloorsTerrain> outTerrains = new();
    private readonly List<WmoFloorsMap> outMaps = new();

    private class WmoRoot
    {
        public string File = "";
        public int WmoId;
        public int GroupsCount;
        public uint[]? GroupFiles;
        public bool HasAreas;
        public bool Tilted;
        public int Index = -1;
    }

    private struct Placement
    {
        public WmoRoot Wmo;
        public int NameSet;
        public Matrix4x4 LocalToWorld;
        // from the file, only to find objects close to each other
        public Vector3 Min, Max;
    }

    private class MapObjects
    {
        public int MapId;
        public string Directory = "";
        public readonly List<Placement> Placements = new();
        public readonly HashSet<(int x, int y)> Blocks = new();
    }

    /// <param name="readFile">called from several threads at the same time</param>
    /// <param name="areas">which parts of which buildings have areas</param>
    /// <param name="cancel">stops the work when the view is closed</param>
    public WmoFloorsBuilder(Func<string, PooledArray<byte>?> readFile, WmoAreaTableStore areas, CancellationToken cancel = default)
    {
        this.readFile = readFile;
        this.areas = areas;
        this.cancel = cancel;
    }

    /// <summary>First step: objects of a single map</summary>
    public void AddMap(int mapId, string directory)
    {
        cancel.ThrowIfCancellationRequested();
        using var wdt = readFile($"World\\Maps\\{directory}\\{directory}.wdt");
        if (wdt == null)
            return;

        var map = new MapObjects { MapId = mapId, Directory = directory };
        var added = new HashSet<int>();
        ReadPlacements(wdt.AsSpan(), map, added, true);

        var main = FindChunk(wdt.AsSpan(), "MAIN");
        for (int i = 0; i < Constants.Blocks * Constants.Blocks && (i + 1) * 8 <= main.Length; ++i)
        {
            if ((main[i * 8] & 1) == 0)
                continue;
            cancel.ThrowIfCancellationRequested();
            int column = i % Constants.Blocks, row = i / Constants.Blocks;
            map.Blocks.Add((row, column));
            // the objects have their own file since Cataclysm
            using var adt = readFile($"World\\Maps\\{directory}\\{directory}_{column}_{row}_obj0.adt") ??
                            readFile($"World\\Maps\\{directory}\\{directory}_{column}_{row}.adt");
            if (adt != null)
                ReadPlacements(adt.AsSpan(), map, added, false);
        }

        var withAreas = map.Placements.Where(p => p.Wmo.HasAreas).ToList();
        map.Placements.RemoveAll(p => !p.Wmo.HasAreas && !withAreas.Exists(o =>
            p.Min.X <= o.Max.X && p.Max.X >= o.Min.X &&
            p.Min.Y <= o.Max.Y && p.Max.Y >= o.Min.Y &&
            p.Min.Z <= o.Max.Z && p.Max.Z >= o.Min.Z));
        if (withAreas.Count > 0)
            maps.Add(map);
    }

    private void ReadPlacements(ReadOnlySpan<byte> file, MapObjects map, HashSet<int> added, bool global)
    {
        var names = FindChunk(file, "MWMO");
        var offsets = FindChunk(file, "MWID");
        var definitions = FindChunk(file, "MODF");
        const int size = 64;
        for (; definitions.Length >= size; definitions = definitions.Slice(size))
        {
            int name = Int(definitions, 0);
            int uniqueId = Int(definitions, 4);
            var flags = (MODFFlags)Short(definitions, 56);
            if (!global && !added.Add(uniqueId))
                continue; // stands on several blocks

            string wmoFile;
            if (flags.HasFlag(MODFFlags.modf_entry_is_filedata_id))
                wmoFile = new FileId((uint)name).ToString();
            else
            {
                int nameOffset = offsets.IsEmpty ? name : (name + 1) * 4 <= offsets.Length ? Int(offsets, name * 4) : -1;
                if (nameOffset < 0 || nameOffset >= names.Length)
                    continue;
                var path = names.Slice(nameOffset);
                int end = path.IndexOf((byte)0);
                wmoFile = Encoding.UTF8.GetString(end < 0 ? path : path.Slice(0, end)).ToLowerInvariant();
            }

            if (GetRoot(wmoFile) is not { } wmo)
                continue;

            var position = Vector(definitions, 8);
            var rotation = Vector(definitions, 20);
            var min = Vector(definitions, 32);
            var max = Vector(definitions, 44);
            float scale = flags.HasFlag(MODFFlags.modf_unk_has_scale) ? Short(definitions, 62) / 1024.0f : 1;
            const float half = Constants.MapSize / 2;
            if (!global)
                position = new Vector3(half - position.Z, half - position.X, position.Y);
            wmo.Tilted |= Math.Abs(rotation.X) > 5 || Math.Abs(rotation.Z) > 5;

            map.Placements.Add(new Placement
            {
                Wmo = wmo,
                NameSet = Short(definitions, 60),
                LocalToWorld = Matrix4x4.CreateScale(scale) *
                               Matrix4x4.CreateFromQuaternion(Utilities.FromEuler(rotation.X, rotation.Y + 180, rotation.Z)) *
                               Matrix4x4.CreateTranslation(position),
                Min = new Vector3(half - max.Z, half - max.X, min.Y),
                Max = new Vector3(half - min.Z, half - min.X, max.Y)
            });
        }
    }

    private WmoRoot? GetRoot(string file)
    {
        if (roots.TryGetValue(file, out var root))
            return root;

        using var bytes = readFile(file);
        if (bytes != null)
        {
            var header = FindChunk(bytes.AsSpan(), "MOHD");
            if (header.Length >= 36)
            {
                root = new WmoRoot { File = file, WmoId = Int(header, 32), GroupsCount = Int(header, 4) };
                root.HasAreas = areas.HasAreas(root.WmoId);
                var groupFiles = FindChunk(bytes.AsSpan(), "GFID");
                if (groupFiles.Length >= root.GroupsCount * 4)
                    root.GroupFiles = MemoryMarshal.Cast<byte, uint>(groupFiles.Slice(0, root.GroupsCount * 4)).ToArray();
            }
        }

        roots[file] = root;
        return root;
    }

    /// <summary>Second step, after all maps are added</summary>
    public void Write(Stream stream, Action<int, int>? progress = null)
    {
        stream.Write(MemoryMarshal.AsBytes([default(WmoFloorsHeader)])); // the place for the final one

        var wmos = maps.SelectMany(m => m.Placements).Select(p => p.Wmo).Distinct().ToList();
        int total = wmos.Count + maps.Count, done = 0;
        for (int i = 0; i < wmos.Count; ++i)
            wmos[i].Index = i;
        outWmos.AddRange(new WmoFloorsWmo[wmos.Count]);
        Parallel.ForEach(wmos, new ParallelOptions { MaxDegreeOfParallelism = MaxThreads, CancellationToken = cancel }, wmo =>
        {
            var groups = EncodeWmo(wmo);
            lock (stream)
            {
                WriteWmo(stream, wmo, groups);
                progress?.Invoke(++done, total);
            }
        });

        foreach (var map in maps)
        {
            WriteMap(stream, map);
            progress?.Invoke(++done, total);
        }

        stream.Write(new byte[(8 - stream.Position % 8) % 8]);
        var header = new WmoFloorsHeader
        {
            Magic = WmoFloorsHeader.ExpectedMagic,
            Version = WmoFloorsHeader.ExpectedVersion,
            AreasHash = areas.ContentHash,
            WmosCount = outWmos.Count,
            GroupsCount = outGroups.Count,
            MapsCount = outMaps.Count,
            PlacementsCount = outPlacements.Count,
            TerrainsCount = outTerrains.Count,
            DirectoryOffset = stream.Position
        };
        // the order WmoFloorsFile reads them in
        WriteList(stream, outWmos);
        WriteList(stream, outGroups);
        WriteList(stream, outPlacements);
        WriteList(stream, outTerrains);
        WriteList(stream, outMaps);

        stream.Position = 0;
        stream.Write(MemoryMarshal.AsBytes([header]));
    }

    private static void WriteList<T>(Stream stream, List<T> list) where T : unmanaged =>
        stream.Write(MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(list)));

    private List<(WmoFloorsGroup group, byte[] content)> EncodeWmo(WmoRoot wmo)
    {
        var groups = new List<(WmoFloorsGroup, byte[])>();
        for (int i = 0; i < wmo.GroupsCount; ++i)
        {
            cancel.ThrowIfCancellationRequested();
            string file = wmo.GroupFiles != null
                ? new FileId(wmo.GroupFiles[i]).ToString()
                : wmo.File.Replace(".wmo", $"_{i:000}.wmo", StringComparison.OrdinalIgnoreCase);
            using var bytes = readFile(file);
            if (bytes != null && EncodeGroup(bytes.AsSpan(), wmo.Tilted, out var group, out var content))
                groups.Add((group, content));
        }

        return groups;
    }

    private void WriteWmo(Stream stream, WmoRoot wmo, List<(WmoFloorsGroup group, byte[] content)> groups)
    {
        outWmos[wmo.Index] = new WmoFloorsWmo { WmoId = wmo.WmoId, FirstGroup = outGroups.Count, GroupsCount = groups.Count };
        foreach (var (group, content) in groups)
        {
            outGroups.Add(group with { Offset = stream.Position });
            stream.Write(content);
        }
    }

    private static bool EncodeGroup(ReadOnlySpan<byte> file, bool tilted, out WmoFloorsGroup group, out byte[] encoded)
    {
        group = default;
        encoded = [];
        const int headerSize = 68;
        var content = FindChunk(file, "MOGP");
        if (content.Length < headerSize)
            return false;
        int groupId = Int(content, 56);
        var chunks = content.Slice(headerSize);
        var materials = FindChunk(chunks, "MOPY");
        var indices = MemoryMarshal.Cast<byte, ushort>(FindChunk(chunks, "MOVI"));
        var vertices = MemoryMarshal.Cast<byte, Vector3>(FindChunk(chunks, "MOVT"));

        var triangles = new List<UShort3>();
        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        for (int i = 0; i + 2 < indices.Length && i / 3 * 2 < materials.Length; i += 3)
        {
            // the same triangles objects collide with
            var flags = (WorldMapObjectPoly.Flags)materials[i / 3 * 2];
            bool visible = (flags & (WorldMapObjectPoly.Flags.F_RENDER | WorldMapObjectPoly.Flags.F_DETAIL)) == WorldMapObjectPoly.Flags.F_RENDER;
            if (!visible && (flags & WorldMapObjectPoly.Flags.F_COLLISION) == 0)
                continue;

            var triangle = new UShort3 { X = indices[i], Y = indices[i + 1], Z = indices[i + 2] };
            if (Math.Max(triangle.X, Math.Max(triangle.Y, triangle.Z)) >= vertices.Length)
                continue;

            Vector3 a = vertices[triangle.X], b = vertices[triangle.Y], c = vertices[triangle.Z];
            // nobody stands on walls and ceilings
            var normal = Vector3.Cross(b - a, c - a);
            float length = normal.Length();
            if (length == 0 || !tilted && normal.Z < 0.01f * length)
                continue;

            triangles.Add(triangle);
            min = Vector3.Min(min, Vector3.Min(a, Vector3.Min(b, c)));
            max = Vector3.Max(max, Vector3.Max(a, Vector3.Max(b, c)));
        }

        if (triangles.Count == 0)
            return false;

        // triangles close to each other land in the same block
        var size = max - min;
        var scale = new Vector3(ushort.MaxValue) / Vector3.Max(size, new Vector3(1e-6f));
        var keys = new uint[triangles.Count];
        for (int i = 0; i < keys.Length; ++i)
        {
            var center = ((vertices[triangles[i].X] + vertices[triangles[i].Y] + vertices[triangles[i].Z]) / 3 - min) / MathF.Max(size.X, MathF.Max(size.Y, size.Z)) * 1023;
            keys[i] = Spread((uint)center.X) | Spread((uint)center.Y) << 1 | Spread((uint)center.Z) << 2;
        }
        keys.AsSpan().Sort(CollectionsMarshal.AsSpan(triangles));

        var newIndices = new int[vertices.Length];
        var outVertices = new List<UShort3>();
        var outTriangles = CollectionsMarshal.AsSpan(triangles);
        ushort Remap(ReadOnlySpan<Vector3> vertices, ushort index)
        {
            if (newIndices[index] == 0)
            {
                var v = (vertices[index] - min) * scale + new Vector3(0.5f);
                outVertices.Add(new UShort3 { X = Clamp(v.X), Y = Clamp(v.Y), Z = Clamp(v.Z) });
                newIndices[index] = outVertices.Count;
            }

            return (ushort)(newIndices[index] - 1);
        }

        foreach (ref var triangle in outTriangles)
            triangle = new UShort3 { X = Remap(vertices, triangle.X), Y = Remap(vertices, triangle.Y), Z = Remap(vertices, triangle.Z) };

        group = new WmoFloorsGroup
        {
            Min = min,
            Size = size,
            GroupId = groupId,
            TrianglesCount = triangles.Count,
            VerticesCount = outVertices.Count
        };

        var blocks = new UShort3[group.BlocksCount * 2];
        for (int i = 0; i < blocks.Length; i += 2)
        {
            var low = new Vector3(ushort.MaxValue);
            var high = Vector3.Zero;
            foreach (var triangle in outTriangles.Slice(i / 2 * WmoFloorsGroup.TrianglesInBlock,
                         Math.Min(WmoFloorsGroup.TrianglesInBlock, triangles.Count - i / 2 * WmoFloorsGroup.TrianglesInBlock)))
            {
                Vector3 a = outVertices[triangle.X].ToVector(), b = outVertices[triangle.Y].ToVector(), c = outVertices[triangle.Z].ToVector();
                low = Vector3.Min(low, Vector3.Min(a, Vector3.Min(b, c)));
                high = Vector3.Max(high, Vector3.Max(a, Vector3.Max(b, c)));
            }

            blocks[i] = new UShort3 { X = (ushort)low.X, Y = (ushort)low.Y, Z = (ushort)low.Z };
            blocks[i + 1] = new UShort3 { X = (ushort)high.X, Y = (ushort)high.Y, Z = (ushort)high.Z };
        }

        encoded = MemoryMarshal.AsBytes<UShort3>([.. blocks, .. outTriangles, .. CollectionsMarshal.AsSpan(outVertices)]).ToArray();
        return true;
    }

    private static uint Spread(uint value)
    {
        value &= 1023;
        value = (value | value << 16) & 0x030000FF;
        value = (value | value << 8) & 0x0300F00F;
        value = (value | value << 4) & 0x030C30C3;
        return (value | value << 2) & 0x09249249;
    }

    private static ushort Clamp(float value) => (ushort)Math.Clamp(value, 0, ushort.MaxValue);

    private void WriteMap(Stream stream, MapObjects map)
    {
        var outMap = new WmoFloorsMap { MapId = map.MapId, FirstPlacement = outPlacements.Count, FirstTerrain = outTerrains.Count };
        var chunks = new HashSet<int>();
        foreach (var placement in map.Placements)
        {
            var wmo = outWmos[placement.Wmo.Index];
            var min = new Vector3(float.MaxValue);
            var max = new Vector3(float.MinValue);
            foreach (ref readonly var group in CollectionsMarshal.AsSpan(outGroups).Slice(wmo.FirstGroup, wmo.GroupsCount))
            {
                for (int corner = 0; corner < 8; ++corner)
                {
                    var local = group.Min + group.Size * new Vector3(corner & 1, corner >> 1 & 1, corner >> 2);
                    var world = Vector3.Transform(local, placement.LocalToWorld);
                    min = Vector3.Min(min, world);
                    max = Vector3.Max(max, world);
                }
            }

            if (min.X > max.X || !Matrix4x4.Invert(placement.LocalToWorld, out var worldToLocal))
                continue;

            outPlacements.Add(new WmoFloorsPlacement
            {
                Wmo = placement.Wmo.Index, NameSet = placement.NameSet, WorldToLocal = worldToLocal, Min = min, Max = max
            });

            if (!placement.Wmo.HasAreas)
                continue; // whatever it hides or not, it is the area of the terrain
            var (x0, y0) = ToChunk(max.X, max.Y);
            var (x1, y1) = ToChunk(min.X, min.Y);
            for (int x = x0; x <= x1; ++x)
                for (int y = y0; y <= y1; ++y)
                    chunks.Add(WmoFloorsTerrain.GetKey(x, y));
        }

        const int perBlock = Constants.ChunksInBlockX;
        foreach (var block in chunks.GroupBy(key => (x: key / WmoFloorsTerrain.Blocks / perBlock, y: key % WmoFloorsTerrain.Blocks / perBlock)))
        {
            if (!map.Blocks.Contains(block.Key))
                continue;
            cancel.ThrowIfCancellationRequested();
            using var adt = readFile($"World\\Maps\\{map.Directory}\\{map.Directory}_{block.Key.y}_{block.Key.x}.adt");
            if (adt != null)
                WriteTerrain(stream, adt.AsSpan(), block.Key.x * perBlock, block.Key.y * perBlock, chunks);
        }

        outMap.PlacementsCount = outPlacements.Count - outMap.FirstPlacement;
        outMap.TerrainsCount = outTerrains.Count - outMap.FirstTerrain;
        CollectionsMarshal.AsSpan(outTerrains).Slice(outMap.FirstTerrain).Sort(static (a, b) => a.Key.CompareTo(b.Key));
        outMaps.Add(outMap);
    }

    private static (int x, int y) ToChunk(float x, float y)
    {
        return (Convert(x), Convert(y));
        static int Convert(float value) =>
            Math.Clamp((int)MathF.Floor((Constants.MapSize / 2 - value) / Constants.ChunkSize), 0, WmoFloorsTerrain.Blocks - 1);
    }

    private void WriteTerrain(Stream stream, ReadOnlySpan<byte> adt, int firstX, int firstY, HashSet<int> chunks)
    {
        const int headerSize = 128;
        const uint highResolutionHoles = 0x10000;
        Span<ushort> heights = stackalloc ushort[Constants.VerticesInChunk];
        int index = 0;
        foreach (var (name, offset, length) in new Chunks(adt))
        {
            if (name != ToName("MCNK"))
                continue;
            int row = index / Constants.ChunksInBlockX, column = index % Constants.ChunksInBlockX;
            index++;
            int key = WmoFloorsTerrain.GetKey(firstX + row, firstY + column);
            var chunk = adt.Slice(offset, length);
            if (!chunks.Contains(key) || chunk.Length < headerSize)
                continue;
            var source = MemoryMarshal.Cast<byte, float>(FindChunk(chunk.Slice(headerSize), "MCVT"));
            if (source.Length < heights.Length)
                continue;
            source = source.Slice(0, heights.Length);

            ulong holes = 0;
            if (((uint)Int(chunk, 0) & highResolutionHoles) != 0)
                holes = BinaryPrimitives.ReadUInt64LittleEndian(chunk.Slice(20));
            else if (Short(chunk, 60) is var lowResolution and not 0)
            {
                for (int i = 0; i < 64; ++i)
                {
                    if ((lowResolution & 1 << (i / 16 * 4 + i % 8 / 2)) != 0)
                        holes |= 1UL << i;
                }
            }

            float min = float.MaxValue, max = float.MinValue;
            foreach (var height in source)
            {
                min = Math.Min(min, height);
                max = Math.Max(max, height);
            }

            for (int i = 0; i < heights.Length; ++i)
                heights[i] = max > min ? Clamp((source[i] - min) / (max - min) * ushort.MaxValue + 0.5f) : (ushort)0;

            outTerrains.Add(new WmoFloorsTerrain
            {
                Key = key, Offset = stream.Position, Holes = holes, HeightRange = max - min,
                MinHeight = min + BinaryPrimitives.ReadSingleLittleEndian(chunk.Slice(112))
            });
            stream.Write(MemoryMarshal.AsBytes(heights));
        }
    }

    private static int Int(ReadOnlySpan<byte> bytes, int offset) => BinaryPrimitives.ReadInt32LittleEndian(bytes.Slice(offset));
    private static int Short(ReadOnlySpan<byte> bytes, int offset) => BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(offset));
    private static Vector3 Vector(ReadOnlySpan<byte> bytes, int offset) => MemoryMarshal.Read<Vector3>(bytes.Slice(offset));

    private static ReadOnlySpan<byte> FindChunk(ReadOnlySpan<byte> bytes, string name)
    {
        uint searched = ToName(name);
        foreach (var chunk in new Chunks(bytes))
        {
            if (chunk.name == searched)
                return bytes.Slice(chunk.offset, chunk.length);
        }

        return default;
    }

    private static uint ToName(string name) => (uint)(name[0] << 24 | name[1] << 16 | name[2] << 8 | name[3]);

    private ref struct Chunks(ReadOnlySpan<byte> bytes)
    {
        private readonly ReadOnlySpan<byte> bytes = bytes;
        private int next = 0;

        public (uint name, int offset, int length) Current { get; private set; }

        public Chunks GetEnumerator() => this;

        public bool MoveNext()
        {
            if (next + 8 > bytes.Length)
                return false;
            int length = Int(bytes, next + 4);
            int offset = next + 8;
            if (length < 0 || length > bytes.Length - offset)
                length = bytes.Length - offset;
            Current = ((uint)Int(bytes, next), offset, length);
            next = offset + length;
            return true;
        }
    }
}
