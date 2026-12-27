using WDE.PacketViewer.Utils;
using WowPacketParser.Proto;

namespace WDE.SniffRenderer.Rendering;

/// <summary>Where the client build keeps the look of a player inside the packed byte fields.</summary>
public readonly record struct PlayerFieldLayout(int SexByteInUnitBytes0, int FacialHairByteInPlayerBytes2)
{
    // 6.0 moved the sex to the last byte of UNIT_FIELD_BYTES_0 (the power type got its own field),
    // 7.0 moved the facial hair to the last byte of PLAYER_BYTES_2 (the first three are custom display options)
    private const ulong FirstWarlordsBuild = 19000;
    private const ulong FirstLegionBuild = 22248;

    public static PlayerFieldLayout ForBuild(ulong build) => new(
        build >= FirstWarlordsBuild ? 3 : 2,
        build >= FirstLegionBuild ? 3 : 0);

    // 7.0 (UNIT_VIRTUAL_ITEM_SLOT_ID): two values per weapon, the item and its appearance
    public static bool HasItemPairs(ulong build) => build >= FirstLegionBuild;

    // 7.0 took the options away together with their PLAYER_FLAGS
    public static bool HasHideFlags(ulong build) => build < FirstLegionBuild;
}

/// <summary>Builds <see cref="PlayerAppearance"/> out of the update fields of a player.</summary>
public static class PlayerAppearanceDecoder
{
    private static byte Byte(long value, int index) => (byte)((value >> (index * 8)) & 0xFF);

    /// <summary>The look after the given field values (null = not in this update). Returns
    /// <paramref name="previous"/> itself when nothing changed, null when nothing is known yet.</summary>
    public static PlayerAppearance? Apply(PlayerAppearance? previous, PlayerFieldLayout layout,
        long? unitBytes0, long? playerBytes, long? playerBytes2)
    {
        return Apply(previous,
            unitBytes0.HasValue ? Byte(unitBytes0.Value, 0) : null,
            unitBytes0.HasValue ? Byte(unitBytes0.Value, 1) : null,
            unitBytes0.HasValue ? Byte(unitBytes0.Value, layout.SexByteInUnitBytes0) : null,
            playerBytes,
            playerBytes2.HasValue ? Byte(playerBytes2.Value, layout.FacialHairByteInPlayerBytes2) : null,
            // the bytes before the facial hair, where it is the last one
            playerBytes2.HasValue && layout.FacialHairByteInPlayerBytes2 == 3 ? (int)(playerBytes2.Value & 0xFFFFFF) : null);
    }

    /// <summary>The same with race, class and sex as separate values, the way the structured format has them.</summary>
    public static PlayerAppearance? Apply(PlayerAppearance? previous, byte? race, byte? @class, byte? sex,
        long? playerBytes, byte? facialHair, int? customDisplay = null)
    {
        if (race == null && @class == null && sex == null && playerBytes == null && facialHair == null && customDisplay == null)
            return previous;

        var current = previous ?? new PlayerAppearance();
        var result = new PlayerAppearance(current)
        {
            Race = race ?? current.Race,
            Class = @class ?? current.Class,
            Sex = sex ?? current.Sex,
            Skin = playerBytes.HasValue ? Byte(playerBytes.Value, 0) : current.Skin,
            Face = playerBytes.HasValue ? Byte(playerBytes.Value, 1) : current.Face,
            HairStyle = playerBytes.HasValue ? Byte(playerBytes.Value, 2) : current.HairStyle,
            HairColor = playerBytes.HasValue ? Byte(playerBytes.Value, 3) : current.HairColor,
            FacialHair = facialHair ?? current.FacialHair,
            CustomDisplay0 = customDisplay.HasValue ? Byte(customDisplay.Value, 0) : current.CustomDisplay0,
            CustomDisplay1 = customDisplay.HasValue ? Byte(customDisplay.Value, 1) : current.CustomDisplay1,
            CustomDisplay2 = customDisplay.HasValue ? Byte(customDisplay.Value, 2) : current.CustomDisplay2,
        };
        return previous != null && result.Equals(previous) ? previous : result;
    }

    private const long PlayerFlagHideHelm = 0x400;
    private const long PlayerFlagHideCloak = 0x800;

    public static PlayerAppearance? ApplyFlags(PlayerAppearance? previous, long? playerFlags)
    {
        if (!playerFlags.HasValue)
            return previous;
        bool hideHelm = (playerFlags.Value & PlayerFlagHideHelm) != 0;
        bool hideCloak = (playerFlags.Value & PlayerFlagHideCloak) != 0;
        if ((previous?.HideHelm ?? false) == hideHelm && (previous?.HideCloak ?? false) == hideCloak)
            return previous;
        return new PlayerAppearance(previous ?? new PlayerAppearance()) { HideHelm = hideHelm, HideCloak = hideCloak };
    }

    // 6.x+: one PLAYER_VISIBLE_ITEM field of two values per slot (item id, then appearance modifier and
    // item visual as two shorts); before that a PLAYER_VISIBLE_ITEM_<n>_ENTRYID field per slot
    private static readonly string[] packedItemFields = MakeNames(PlayerAppearance.SlotCount * 2,
        i => i == 0 ? "PLAYER_VISIBLE_ITEM" : "PLAYER_VISIBLE_ITEM + " + i);
    private static readonly string[] entryItemFields = MakeNames(PlayerAppearance.SlotCount,
        i => "PLAYER_VISIBLE_ITEM_" + (i + 1) + "_ENTRYID");

    private static string[] MakeNames(int count, Func<int, string> name)
    {
        var names = new string[count];
        for (int i = 0; i < count; ++i)
            names[i] = name(i);
        return names;
    }

    /// <summary>The look after the update fields of one create or update block of a player.</summary>
    public static unsafe PlayerAppearance? Apply(PlayerAppearance? previous, ulong gameBuild, UpdateValues values)
    {
        if (values.ValuesCase == UpdateValues.ValuesOneofCase.Fields)
        {
            // the structured format carries race, class and sex of the unit, but no player fields
            var unit = values.Fields.Unit;
            if (unit == null)
                return previous;
            return Apply(previous,
                unit->Race != null ? (byte)unit->Race->Value : null,
                unit->ClassId != null ? (byte)unit->ClassId->Value : null,
                unit->Sex != null ? (byte)unit->Sex->Value : null,
                null, null);
        }

        var appearance = Apply(previous, PlayerFieldLayout.ForBuild(gameBuild),
            values.GetIntOrNull("UNIT_FIELD_BYTES_0"),
            values.GetIntOrNull("PLAYER_BYTES"),
            values.GetIntOrNull("PLAYER_BYTES_2"));

        if (PlayerFieldLayout.HasHideFlags(gameBuild))
            appearance = ApplyFlags(appearance, values.GetIntOrNull("PLAYER_FLAGS"));

        for (int slot = 0; slot < PlayerAppearance.SlotCount; ++slot)
        {
            bool hasItem = values.TryGetInt(packedItemFields[slot * 2], out var itemId);
            bool hasMod = values.TryGetInt(packedItemFields[slot * 2 + 1], out var mod);
            if (!hasItem && !hasMod)
                hasItem = values.TryGetInt(entryItemFields[slot], out itemId);
            if (!hasItem && !hasMod)
                continue;
            appearance ??= new PlayerAppearance();
            appearance = appearance.WithItem(slot,
                hasItem ? (uint)itemId : appearance.GetItem(slot),
                hasMod ? (ushort)(mod & 0xFFFF) : appearance.GetItemAppearanceMod(slot));
        }
        return appearance;
    }
}
