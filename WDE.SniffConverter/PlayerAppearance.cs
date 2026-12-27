namespace WDE.SniffRenderer.Rendering;

/// <summary>How a player looked at one moment of the sniff: race, sex, customization and the items shown
/// in the equipment slots. Immutable - a change makes a new object, so a reference compare tells whether
/// the look changed.</summary>
public sealed class PlayerAppearance : IEquatable<PlayerAppearance>
{
    // equipment slots of the visible items (the order of the client's equipment slots)
    public const int SlotHead = 0;
    public const int SlotShoulders = 2;
    public const int SlotShirt = 3;
    public const int SlotChest = 4;
    public const int SlotWaist = 5;
    public const int SlotLegs = 6;
    public const int SlotFeet = 7;
    public const int SlotWrists = 8;
    public const int SlotHands = 9;
    public const int SlotBack = 14;
    public const int SlotMainHand = 15;
    public const int SlotOffHand = 16;
    public const int SlotRanged = 17;
    public const int SlotTabard = 18;
    public const int SlotCount = 19;

    public byte Race { get; init; }
    public byte Class { get; init; }
    public byte Sex { get; init; }
    public byte Skin { get; init; }
    public byte Face { get; init; }
    public byte HairStyle { get; init; }
    public byte HairColor { get; init; }
    public byte FacialHair { get; init; }
    // the looks which only some classes have (demon hunters: tattoos, horns, blindfold), 0 = none
    public byte CustomDisplay0 { get; init; }
    public byte CustomDisplay1 { get; init; }
    public byte CustomDisplay2 { get; init; }
    // interface options of the player: the item is worn, but not shown
    public bool HideHelm { get; init; }
    public bool HideCloak { get; init; }

    // item id per equipment slot (0 = empty) and its appearance modifier (0 = the base look)
    private readonly uint[] items = new uint[SlotCount];
    private readonly ushort[] itemAppearanceMods = new ushort[SlotCount];

    public uint GetItem(int slot) => (uint)slot < SlotCount ? items[slot] : 0;
    public ushort GetItemAppearanceMod(int slot) => (uint)slot < SlotCount ? itemAppearanceMods[slot] : (ushort)0;

    public PlayerAppearance WithItem(int slot, uint itemId, ushort appearanceMod)
    {
        if ((uint)slot >= SlotCount || (items[slot] == itemId && itemAppearanceMods[slot] == appearanceMod))
            return this;
        var copy = new PlayerAppearance(this);
        copy.items[slot] = itemId;
        copy.itemAppearanceMods[slot] = appearanceMod;
        return copy;
    }

    public PlayerAppearance()
    {
    }

    public PlayerAppearance(PlayerAppearance other)
    {
        Race = other.Race;
        Class = other.Class;
        Sex = other.Sex;
        Skin = other.Skin;
        Face = other.Face;
        HairStyle = other.HairStyle;
        HairColor = other.HairColor;
        FacialHair = other.FacialHair;
        CustomDisplay0 = other.CustomDisplay0;
        CustomDisplay1 = other.CustomDisplay1;
        CustomDisplay2 = other.CustomDisplay2;
        HideHelm = other.HideHelm;
        HideCloak = other.HideCloak;
        other.items.CopyTo(items, 0);
        other.itemAppearanceMods.CopyTo(itemAppearanceMods, 0);
    }

    public bool Equals(PlayerAppearance? other)
    {
        if (other is null)
            return false;
        return Race == other.Race && Class == other.Class && Sex == other.Sex && Skin == other.Skin &&
               Face == other.Face && HairStyle == other.HairStyle && HairColor == other.HairColor &&
               FacialHair == other.FacialHair && CustomDisplay0 == other.CustomDisplay0 && CustomDisplay1 == other.CustomDisplay1 &&
               CustomDisplay2 == other.CustomDisplay2 && HideHelm == other.HideHelm && HideCloak == other.HideCloak && items.AsSpan().SequenceEqual(other.items) &&
               itemAppearanceMods.AsSpan().SequenceEqual(other.itemAppearanceMods);
    }

    public override bool Equals(object? obj) => Equals(obj as PlayerAppearance);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Race);
        hash.Add(Sex);
        hash.Add(Skin);
        hash.Add(Face);
        hash.Add(HairStyle);
        hash.Add(HairColor);
        hash.Add(FacialHair);
        foreach (var item in items)
            hash.Add(item);
        return hash.ToHashCode();
    }
}
