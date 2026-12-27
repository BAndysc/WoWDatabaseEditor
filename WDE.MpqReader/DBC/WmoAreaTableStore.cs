using WDE.Common.DBC;

namespace WDE.MpqReader.DBC;

/// <summary>
/// Areas of the parts (groups) of world map objects: caves, buildings, whole cities.
/// Only the rows with an area are kept, two thirds of the table have none.
/// </summary>
public class WmoAreaTableStore
{
    /// <summary>Group id of the row describing the whole object</summary>
    public const int WholeObject = -1;

    private readonly Dictionary<(int wmoId, int nameSet, int groupId), int> areas = new();
    private readonly HashSet<int> wmosWithAreas = new();

    /// <summary>Changes when the areas change, the same in every run</summary>
    public uint ContentHash { get; private set; } = 2166136261;

    public WmoAreaTableStore() { }

    public WmoAreaTableStore(IEnumerable<IDbcIterator> rows)
    {
        foreach (var row in rows)
            Add(row.GetInt(1), row.GetInt(2), row.GetInt(3), row.GetInt(10));
    }

    public WmoAreaTableStore(IEnumerable<IWdcIterator> rows)
    {
        // the public definitions of 7.3.5 have some columns moved by one: the name set is called SoundProviderPref there
        // and NameSetID is a music (675 almost everywhere). There are only a few name sets, so the data tells which it is
        var nameSetField = "NameSetID";
        foreach (var row in rows)
        {
            if (row.GetInt(nameSetField) > byte.MaxValue)
            {
                nameSetField = "SoundProviderPref";
                break;
            }
        }

        foreach (var row in rows)
            Add(row.GetInt("WMOID"), row.GetInt(nameSetField), row.GetInt("WMOGroupID"), row.GetInt("AreaTableID"));
    }

    public void Add(int wmoId, int nameSet, int groupId, int areaId)
    {
        if (areaId == 0)
            return;
        areas[(wmoId, nameSet, groupId)] = areaId;
        wmosWithAreas.Add(wmoId);
        ContentHash = Hash(Hash(Hash(Hash(ContentHash, wmoId), nameSet), groupId), areaId);
    }

    private static uint Hash(uint hash, int value) => (hash ^ (uint)value) * 16777619;

    public bool HasAreas(int wmoId) => wmosWithAreas.Contains(wmoId);

    /// <summary>0 = the group has no area of its own</summary>
    public int GetAreaId(int wmoId, int nameSet, int groupId) => areas.GetValueOrDefault((wmoId, nameSet, groupId));
}
