using WDE.Common.DBC;

namespace WDE.MpqReader.DBC;

/// <summary>What grows on a terrain texture: up to four small models with their weights.</summary>
public unsafe ref struct GroundEffectTexture
{
    public const int DoodadsCount = 4;
    public readonly uint Id;
    public fixed uint DoodadId[DoodadsCount];
    public fixed uint DoodadWeight[DoodadsCount];
    /// <summary>How many of them grow in a 4 yards wide square, 0 = the default</summary>
    public readonly uint Density;

    public GroundEffectTexture(IDbcIterator row)
    {
        Id = row.GetUInt(0);
        for (int i = 0; i < DoodadsCount; ++i)
        {
            DoodadId[i] = row.GetUInt(1 + i);
            DoodadWeight[i] = row.GetUInt(1 + DoodadsCount + i);
        }
        Density = row.GetUInt(1 + 2 * DoodadsCount);
    }
}

public class GroundEffectTextureStore : NativeBaseDbcStore<uint, GroundEffectTexture>
{
    public GroundEffectTextureStore(IDBC rows) : base(rows.RecordCount)
    {
        int index = 0;
        foreach (var row in rows)
        {
            ref var o = ref this.ElementAt(index++);
            o = new GroundEffectTexture(row);
            Set(o.Id, ref o);
        }
    }

    public GroundEffectTextureStore() : base(0)
    {
    }
}
