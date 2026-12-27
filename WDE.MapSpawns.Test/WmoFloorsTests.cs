using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using NUnit.Framework;
using WDE.MapRenderer.Managers.Areas;
using WDE.MpqReader;
using WDE.MpqReader.DBC;

namespace WDE.MapSpawns.Test;

public class WmoFloorsTests
{
    private const float BlockSize = 533.33333f;
    private const float Center = 32 * BlockSize;
    private const int Row = 32, Column = 32; // the block with coordinates -533..0

    private readonly Dictionary<string, byte[]> files = new(StringComparer.OrdinalIgnoreCase);
    private string path = "";

    [SetUp]
    public void SetUp()
    {
        files.Clear();
        path = Path.GetTempFileName();
    }

    [TearDown]
    public void TearDown() => File.Delete(path);

    private static byte[] Chunk(string name, params byte[][] content)
    {
        var stream = new MemoryStream();
        var bytes = Encoding.ASCII.GetBytes(name);
        Array.Reverse(bytes);
        stream.Write(bytes);
        int length = 0;
        foreach (var part in content)
            length += part.Length;
        stream.Write(BitConverter.GetBytes(length));
        foreach (var part in content)
            stream.Write(part);
        return stream.ToArray();
    }

    private static byte[] Bytes<T>(params T[] values) where T : unmanaged => MemoryMarshal.AsBytes(values.AsSpan()).ToArray();

    private static byte[] Join(params byte[][] parts)
    {
        var stream = new MemoryStream();
        foreach (var part in parts)
            stream.Write(part);
        return stream.ToArray();
    }

    private void AddWmo(string name, int wmoId, params (int groupId, float z)[] groups)
    {
        var header = new int[16];
        header[1] = groups.Length;
        header[8] = wmoId;
        files[name + ".wmo"] = Chunk("MOHD", Bytes(header));
        for (int i = 0; i < groups.Length; ++i)
        {
            var groupHeader = new int[17];
            groupHeader[14] = groups[i].groupId;
            float z = groups[i].z;
            // 40x20 floor
            files[$"{name}_{i:000}.wmo"] = Join(Chunk("MVER", Bytes(17)), Chunk("MOGP", Bytes(groupHeader),
                Chunk("MOPY", [0x20, 0, 0x20, 0]),
                Chunk("MOVI", Bytes<ushort>(0, 1, 2, 0, 2, 3)),
                Chunk("MOVT", Bytes(new Vector3(-20, -10, z), new Vector3(20, -10, z), new Vector3(20, 10, z), new Vector3(-20, 10, z)))));
        }
    }

    private static byte[] Placement(int name, int id, Vector3 position, float rotation, int nameSet)
    {
        var file = new Vector3(Center - position.Y, position.Z, Center - position.X);
        return Join(Bytes(name, id), Bytes(file, new Vector3(0, rotation, 0), file - new Vector3(50), file + new Vector3(50)),
            Bytes<ushort>(0, 0, (ushort)nameSet, 0));
    }

    private void AddMap(string name, float terrainHeight, ushort holes, string[] wmos, params byte[][] placements)
    {
        var main = new int[64 * 64 * 2];
        main[(Row * 64 + Column) * 2] = 1;
        files[$"World\\Maps\\{name}\\{name}.wdt"] = Chunk("MAIN", Bytes(main));

        var names = new MemoryStream();
        var offsets = new List<int>();
        foreach (var wmo in wmos)
        {
            offsets.Add((int)names.Length);
            names.Write(Encoding.ASCII.GetBytes(wmo + ".wmo\0"));
        }

        var adt = new MemoryStream();
        adt.Write(Chunk("MWMO", names.ToArray()));
        adt.Write(Chunk("MWID", Bytes(offsets.ToArray())));
        adt.Write(Chunk("MODF", placements));
        for (int i = 0; i < 256; ++i)
        {
            var header = new byte[128];
            BitConverter.TryWriteBytes(header.AsSpan(60), holes);
            BitConverter.TryWriteBytes(header.AsSpan(112), terrainHeight);
            adt.Write(Chunk("MCNK", header, Chunk("MCVT", Bytes(new float[145]))));
        }
        files[$"World\\Maps\\{name}\\{name}_{Column}_{Row}.adt"] = adt.ToArray();
    }

    private PooledArray<byte>? Read(string file)
    {
        if (!files.TryGetValue(file, out var bytes))
            return null;
        var pooled = new PooledArray<byte>(bytes.Length);
        bytes.CopyTo(pooled.AsArray(), 0);
        return pooled;
    }

    private WmoFloorsFile Build(WmoAreaTableStore areas)
    {
        var builder = new WmoFloorsBuilder(Read, areas);
        builder.AddMap(1, "Test");
        using (var stream = File.Create(path))
            builder.Write(stream);
        return WmoFloorsFile.TryOpen(path, areas.ContentHash)!;
    }

    private static WmoAreaTableStore Areas()
    {
        var areas = new WmoAreaTableStore();
        areas.Add(7, 1, 100, 1497);
        return areas;
    }

    [Test]
    public void Cave_Under_The_Terrain()
    {
        AddWmo("cave", 7, (100, 0), (101, 10));
        AddMap("Test", 50, 0, ["cave"], Placement(0, 1, new Vector3(-100, -100, 20), 0, 1));
        using var file = Build(Areas());

        Assert.IsTrue(file.TryGetFloor(1, new Vector3(-100, -100, 21), out var floor));
        Assert.AreEqual(new WmoFloor(7, 1, 100), floor);
        Assert.IsTrue(file.TryGetFloor(1, new Vector3(-100, -100, 19.8f), out _), "a bit under the floor");
        Assert.IsTrue(file.TryGetFloor(1, new Vector3(-100, -100, 31), out floor));
        Assert.AreEqual(101, floor.GroupId, "upper floor");
        Assert.IsFalse(file.TryGetFloor(1, new Vector3(-100, -100, 51), out _), "on the ground above the cave");
        Assert.IsFalse(file.TryGetFloor(1, new Vector3(-100, -130, 21), out _), "outside");
        Assert.IsFalse(file.TryGetFloor(1, new Vector3(-100, -100, 10), out _), "below");
        Assert.IsFalse(file.TryGetFloor(2, new Vector3(-100, -100, 21), out _), "other map");
    }

    [Test]
    public void Terrain_Hole_Does_Not_Cover_The_Cave()
    {
        AddWmo("cave", 7, (100, 0));
        AddMap("Test", 50, 0xFFFF, ["cave"], Placement(0, 1, new Vector3(-100, -100, 20), 0, 1));
        using var file = Build(Areas());
        Assert.IsTrue(file.TryGetFloor(1, new Vector3(-100, -100, 51), out _));
    }

    [Test]
    public void Rotated_Object()
    {
        AddWmo("cave", 7, (100, 0));
        AddMap("Test", 0, 0, ["cave"], Placement(0, 1, new Vector3(-100, -100, 20), 90, 1));
        using var file = Build(Areas());
        Assert.IsTrue(file.TryGetFloor(1, new Vector3(-100, -85, 21), out _));
        Assert.IsFalse(file.TryGetFloor(1, new Vector3(-85, -100, 21), out _));
    }

    [Test]
    public void Object_Without_Areas_Inside_Another_One()
    {
        AddWmo("cave", 7, (100, 0));
        AddWmo("house", 8, (200, 0));
        AddMap("Test", 0, 0, ["cave", "house"],
            Placement(0, 1, new Vector3(-100, -100, 20), 0, 1),
            Placement(1, 2, new Vector3(-100, -100, 25), 0, 0),
            Placement(1, 3, new Vector3(-400, -400, 25), 0, 0));
        using var file = Build(Areas());
        Assert.IsTrue(file.TryGetFloor(1, new Vector3(-100, -100, 26), out var floor));
        Assert.AreEqual(8, floor.WmoId);
        Assert.IsFalse(file.TryGetFloor(1, new Vector3(-400, -400, 26), out _), "far from everything with areas, not kept");
    }

    [Test]
    public void File_For_Other_Areas_Is_Not_Used()
    {
        AddWmo("cave", 7, (100, 0));
        AddMap("Test", 0, 0, ["cave"], Placement(0, 1, new Vector3(-100, -100, 20), 0, 1));
        var areas = Areas();
        Build(areas).Dispose();
        areas.Add(7, 2, 100, 5);
        Assert.IsNull(WmoFloorsFile.TryOpen(path, areas.ContentHash));
        File.WriteAllBytes(path, [1, 2, 3]);
        Assert.IsNull(WmoFloorsFile.TryOpen(path, areas.ContentHash));
        Assert.IsNull(WmoFloorsFile.TryOpen(path + "missing", areas.ContentHash));
    }
}
