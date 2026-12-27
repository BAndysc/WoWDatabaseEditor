using WDE.Common.DBC;

namespace WDE.MpqReader.DBC;

/// <summary>What a liquid is, no matter how it looks in one place or another</summary>
public enum LiquidKind
{
    Water = 0,
    Ocean = 1,
    Magma = 2,
    Slime = 3
}

public class LiquidType
{
    /// <summary>The material of water which has colors of its own: ley lines, the water of Suramar, the void</summary>
    public const uint ColoredWaterMaterial = 12;
    /// <summary>The material of mist which lies on the ground: not a liquid to look at, only made the same way</summary>
    public const uint MistMaterial = 10;

    public readonly int Id;
    public readonly string Name;
    public readonly LiquidKind Kind;
    public readonly float MaxDarkenDepth;
    public readonly uint MaterialId;
    public readonly string Texture0;
    public readonly string Texture1;
    public readonly string Texture2;
    public readonly string Texture3;
    public readonly string Texture4;
    public readonly string Texture5;
    /// <summary>The colors of a liquid which has its own (0xAARRGGBB, the bright one and the dark one), 0 when it has none</summary>
    public readonly uint Color0;
    public readonly uint Color1;
    
    public LiquidType(IDbcIterator row)
    {
        Id = row.GetInt(0);
        Name = row.GetString(1);
        Kind = (LiquidKind)row.GetUInt(3);
        MaxDarkenDepth = row.GetFloat(6);
        MaterialId = row.GetUInt(14);
        Texture0 = row.GetString(15);
        Texture1 = row.GetString(16);
        Texture2 = row.GetString(17);
        Texture3 = row.GetString(18);
        Texture4 = row.GetString(19);
        Texture5 = row.GetString(20);
    }
    
    public LiquidType(IWdcIterator row)
    {
        Id = row.Id;
        Name = row.GetString("Name");
        Kind = (LiquidKind)row.GetByte("SoundBank"); // the sounds go by what the liquid is
        MaxDarkenDepth = row.GetFloat("MaxDarkenDepth");
        MaterialId = row.GetByte("MaterialID");
        Texture0 = row.GetString("Texture", 0);
        Texture1 = row.GetString("Texture", 1);
        Texture2 = row.GetString("Texture", 2);
        Texture3 = row.GetString("Texture", 3);
        Texture4 = row.GetString("Texture", 4);
        Texture5 = row.GetString("Texture", 5);
        Color0 = (uint)row.GetInt("Color", 0);
        Color1 = (uint)row.GetInt("Color", 1);
    }
}

public class LiquidTypeStore : BaseDbcStore<int, LiquidType>
{
    public LiquidTypeStore(IEnumerable<IWdcIterator> rows)
    {
        foreach (var row in rows)
        {
            var o = new LiquidType(row);
            Set(o.Id, o);
        }
    }
    
    public LiquidTypeStore(IEnumerable<IDbcIterator> rows)
    {
        foreach (var row in rows)
        {
            var o = new LiquidType(row);
            Set(o.Id, o);
        }
    }
}