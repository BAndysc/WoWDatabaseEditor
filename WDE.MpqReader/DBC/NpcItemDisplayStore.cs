using WDE.Common.DBC;

namespace WDE.MpqReader.DBC;

/// <summary>
/// What the creatures which look like characters wear, in the clients which keep it in a table of its own
/// (NpcModelItemSlotDisplayInfo) rather than in CreatureDisplayInfoExtra.
/// </summary>
public class NpcItemDisplayStore
{
    public const int Head = 0, Shoulder = 1, Shirt = 2, Chest = 3, Belt = 4, Legs = 5, Boots = 6, Wrist = 7, Gloves = 8, Tabard = 9, Cape = 10;

    private readonly Dictionary<ulong, uint> items = new();

    public NpcItemDisplayStore()
    {
    }

    public NpcItemDisplayStore(IWDC rows)
    {
        items.EnsureCapacity((int)rows.RecordCount);
        foreach (var row in rows)
            items[Key(row.GetUInt("NpcModelID"), row.GetInt("ItemSlot"))] = row.GetUInt("ItemDisplayInfoID");
    }

    private static ulong Key(uint extraDisplayId, int slot) => ((ulong)extraDisplayId << 8) | (uint)slot;

    /// <summary>The item display in the slot of the CreatureDisplayInfoExtra row, 0 = nothing worn there.</summary>
    public uint GetItem(uint extraDisplayId, int slot) => items.GetValueOrDefault(Key(extraDisplayId, slot));
}
