using TheMaths;
using WDE.Common.DBC;
using WDE.Common.MPQ;
using WDE.MpqReader.Structures;

namespace WDE.MpqReader.DBC;

public enum WeatherKind
{
    None,
    Rain,
    Snow,
    Sand,
    /// <summary>Things which float in the air: leaves, petals, embers</summary>
    Particles
}

public class DbcWeather
{
    // since Mists of Pandaria the kinds are counted from 1, the clear sky
    private const int ClearType = 1;

    public readonly uint Id;
    public readonly WeatherKind Kind;
    public readonly Vector3 Color = Vector3.One;
    /// <summary>How much the light of a storm comes with it, 0 - 1</summary>
    public readonly float StormLight = 1;

    public DbcWeather(IDbcIterator row, GameFilesVersion version)
    {
        int i = 0;
        Id = row.GetUInt(i++);
        i++; // the sound
        int type = version > GameFilesVersion.Cataclysm_4_3_4 ? row.GetInt(i++) : 0;
        Kind = GetKind(type, row.GetInt(i++));
        if (version > GameFilesVersion.Cataclysm_4_3_4)
            i++; // how strong it is
        StormLight = row.GetFloat(i++);
        Color = new Vector3(row.GetFloat(i++), row.GetFloat(i++), row.GetFloat(i++));
        if (row.GetString(i).Contains("RainDropRed", StringComparison.OrdinalIgnoreCase))
            Color *= Red;
    }

    public DbcWeather(IWdcIterator row)
    {
        Id = (uint)row.Id;
        Kind = GetKind(row.GetInt("Type"), row.GetInt("EffectType"));
        Color = new Vector3(row.GetFloat("EffectColor", 0), row.GetFloat("EffectColor", 1), row.GetFloat("EffectColor", 2));
        if (row.HasField("TransitionSkyBox"))
            StormLight = row.GetFloat("TransitionSkyBox");
        if (row.HasField("OverrideColor") && row.GetInt("OverrideColor") is var color and not 0)
            Color = new Vector3((color >> 16) & 0xFF, (color >> 8) & 0xFF, color & 0xFF) / 255f;
    }

    private static readonly Vector3 Red = new(0.8f, 0.05f, 0.05f);

    private static WeatherKind GetKind(int type, int effect)
    {
        int kind = type > ClearType ? type - ClearType : effect;
        return kind is > 0 and <= (int)WeatherKind.Particles ? (WeatherKind)kind : WeatherKind.None;
    }
}

public class WeatherStore : BaseDbcStore<uint, DbcWeather>
{
    public WeatherStore() { }

    public WeatherStore(IEnumerable<IDbcIterator> rows, GameFilesVersion version)
    {
        foreach (var row in rows)
        {
            var o = new DbcWeather(row, version);
            Set(o.Id, o);
        }
    }

    public WeatherStore(IEnumerable<IWdcIterator> rows, GameFilesVersion version)
    {
        foreach (var row in rows)
        {
            var o = new DbcWeather(row);
            Set(o.Id, o);
        }
    }
}
