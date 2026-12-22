using WDE.Common.DBC;
using WDE.MpqReader.Structures;

namespace WDE.MpqReader.DBC;

[Flags]
public enum LightSkyboxFlags : uint
{
    None = 0,
    /// <summary>The animation takes a whole day</summary>
    FullDayAnimation = 1,
    /// <summary>Drawn over the usual sky (gradient, sun, stars, clouds), not instead of it</summary>
    CombineWithSky = 2
}

public class LightSkybox
{
    public readonly uint Id;
    public readonly string Name;
    public readonly LightSkyboxFlags Flags;
    public readonly FileId Model;

    public LightSkybox(IDbcIterator row)
    {
        Id = row.GetUInt(0);
        Name = row.GetString(1);
        Flags = (LightSkyboxFlags)row.GetUInt(2);
        Model = GetModelPath(Name);
    }

    public LightSkybox(IWdcIterator row)
    {
        Id = (uint)row.Id;
        Name = row.GetString("Name");
        Flags = (LightSkyboxFlags)row.GetByte("Flags");
        var file = row.GetInt("SkyboxFileDataID");
        Model = file > 0 ? (FileId)(uint)file : GetModelPath(Name);
    }

    // the data still names the source files of the models
    public static string GetModelPath(string name) => Path.ChangeExtension(name, ".m2");
}

public class LightSkyboxStore : BaseDbcStore<uint, LightSkybox>
{
    public LightSkyboxStore(IEnumerable<IDbcIterator> rows)
    {
        foreach (var row in rows)
        {
            var o = new LightSkybox(row);
            Set(o.Id, o);
        }
    }

    public LightSkyboxStore(IEnumerable<IWdcIterator> rows)
    {
        foreach (var row in rows)
        {
            var o = new LightSkybox(row);
            Set(o.Id, o);
        }
    }
}
