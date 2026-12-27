using WDE.Common.DBC;

namespace WDE.MpqReader.DBC;

/// <summary>
/// Which of the optional parts of a creature's model (armor, horns, a saddle...) a display shows: 4 bits for every group
/// of parts, the number of the part in it. 0 = none of the group, unless the model has a part of that number.
/// </summary>
public class CreatureGeosets
{
    private const int GroupsCount = 16;

    private readonly Dictionary<uint, ulong> byDisplay = new();

    public CreatureGeosets()
    {
    }

    /// <summary>The newer clients: CreatureDisplayInfoGeosetData</summary>
    public CreatureGeosets(IWDC rows)
    {
        foreach (var row in rows)
            Add((uint)row.GetInt("CreatureDisplayInfoID"), row.GetInt("GeosetIndex"), row.GetInt("GeosetValue"));
    }

    public void Add(uint display, int index, int value)
    {
        if (index is >= 0 and < GroupsCount && value is >= 0 and < 16)
            byDisplay[display] = byDisplay.GetValueOrDefault(display) | (ulong)value << (index * 4);
    }

    /// <param name="ofRow">what the display's own row says, in the clients which have it there</param>
    public ulong Get(uint display, int ofRow) => byDisplay.TryGetValue(display, out var parts) ? parts : (uint)ofRow;

    /// <param name="parts">of the display, see <see cref="Get"/></param>
    /// <param name="geoset">number of the part in the model: hundreds are the group, those below 100 are always there</param>
    public static bool IsShown(ulong parts, int geoset)
    {
        int group = geoset / 100 - 1;
        if (group < 0)
            return true;
        int chosen = group < GroupsCount ? (int)(parts >> (group * 4) & 15) : 0;
        return geoset % 100 == chosen;
    }
}
