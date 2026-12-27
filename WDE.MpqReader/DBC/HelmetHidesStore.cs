using WDE.Common.DBC;

namespace WDE.MpqReader.DBC;

/// <summary>
/// Which parts of a character are not seen under a helmet, in the clients which tell it part by part
/// (HelmetGeosetData); the older ones have a row of masks of races (HelmetGeosetVisData).
/// </summary>
public class HelmetHidesStore
{
    // by the kind of helmet and the race: a bit for every group of parts
    private readonly Dictionary<long, ulong> hidden = new();

    public HelmetHidesStore()
    {
    }

    public HelmetHidesStore(IWDC rows)
    {
        foreach (var row in rows)
        {
            int group = row.GetInt("HideGeosetGroup");
            if (group is < 0 or >= 64)
                continue;
            long key = Key(row.GetInt("HelmetGeosetVisDataID"), row.GetInt("RaceID"));
            hidden[key] = hidden.GetValueOrDefault(key) | 1UL << group;
        }
    }

    private static long Key(int helmet, int race) => ((long)helmet << 32) | (uint)race;

    /// <param name="helmet">ItemDisplayInfo.HelmetGeosetVis</param>
    /// <param name="race">of who wears it</param>
    /// <returns>a bit for every group of parts which is hidden</returns>
    public ulong Get(int helmet, int race) => hidden.GetValueOrDefault(Key(helmet, race));
}
