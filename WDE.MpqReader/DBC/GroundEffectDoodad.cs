using ProtoZeroSharp;
using WDE.Common.DBC;

namespace WDE.MpqReader.DBC;

[Flags]
public enum GroundEffectDoodadFlags : uint
{
    IgnoreTerrainColor = 1,
    AlignToTerrain = 2,
}

public ref struct GroundEffectDoodad
{
    public readonly uint Id;
    /// <summary>File name only, in World\NoDXT\Detail. Empty in Legion, see <see cref="ModelFileId"/>.</summary>
    public readonly Utf8NativeString Model;
    /// <summary>The model as the id of its file, 0 in clients which have its name</summary>
    public readonly uint ModelFileId;
    public readonly GroundEffectDoodadFlags Flags;

    public GroundEffectDoodad(IDbcIterator row, ref ArenaAllocator allocator)
    {
        Id = row.GetUInt(0);
        Model = allocator.AllocString(row.GetUtf8String(1));
        Flags = (GroundEffectDoodadFlags)row.GetUInt(2);
    }

    /// <summary>A row of Legion</summary>
    public GroundEffectDoodad(IWdcIterator row)
    {
        Id = (uint)row.Id;
        ModelFileId = (uint)Math.Max(0, row.GetInt("ModelFileID"));
        Flags = (GroundEffectDoodadFlags)row.GetByte("Flags");
    }
}

public class GroundEffectDoodadStore : NativeBaseDbcStore<uint, GroundEffectDoodad>
{
    public GroundEffectDoodadStore(IDBC rows) : base(rows.RecordCount)
    {
        int index = 0;
        foreach (var row in rows)
        {
            ref var o = ref this.ElementAt(index++);
            o = new GroundEffectDoodad(row, ref allocator);
            Set(o.Id, ref o);
        }
    }

    public GroundEffectDoodadStore(IWDC rows) : base(rows.RecordCount)
    {
        int index = 0;
        foreach (var row in rows)
        {
            ref var o = ref this.ElementAt(index++);
            o = new GroundEffectDoodad(row);
            Set(o.Id, ref o);
        }
    }

    public GroundEffectDoodadStore() : base(0)
    {
    }
}
