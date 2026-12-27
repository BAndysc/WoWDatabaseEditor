namespace WDE.MapRenderer.Managers;

/// <summary>Everything that decides how a character model looks: race, sex, customization and the
/// display ids (ItemDisplayInfo) of the worn items, 0 = nothing worn. Used as the cache key of the
/// built model, so two characters that look the same share it.</summary>
public struct CharacterAppearance : IEquatable<CharacterAppearance>
{
    public byte Race;
    public byte Sex;
    public byte Skin;
    public byte Face;
    public byte HairStyle;
    public byte HairColor;
    public byte FacialHair;
    /// <summary>The looks which only some classes have (demon hunters: tattoos, horns, blindfold), 0 = none</summary>
    public byte CustomDisplay0;
    public byte CustomDisplay1;
    public byte CustomDisplay2;
    public uint Helm;
    public uint Shoulder;
    public uint Shirt;
    public uint Chest;
    public uint Belt;
    public uint Legs;
    public uint Boots;
    public uint Wrist;
    public uint Gloves;
    public uint Tabard;
    public uint Cape;
    /// <summary>In the clients where the look of a creature is a list of choices: the row of CreatureDisplayInfoExtra
    /// whose choices these are, 0 = none</summary>
    public uint Look;

    public readonly bool Equals(CharacterAppearance other)
    {
        return Race == other.Race && Sex == other.Sex && Skin == other.Skin && Face == other.Face &&
               HairStyle == other.HairStyle && HairColor == other.HairColor && FacialHair == other.FacialHair &&
               Helm == other.Helm && Shoulder == other.Shoulder && Shirt == other.Shirt && Chest == other.Chest &&
               Belt == other.Belt && Legs == other.Legs && Boots == other.Boots && Wrist == other.Wrist &&
               Gloves == other.Gloves && Tabard == other.Tabard && Cape == other.Cape && Look == other.Look &&
               CustomDisplay0 == other.CustomDisplay0 && CustomDisplay1 == other.CustomDisplay1 && CustomDisplay2 == other.CustomDisplay2;
    }

    public readonly override bool Equals(object? obj) => obj is CharacterAppearance other && Equals(other);

    public readonly override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Race | Sex << 8 | Skin << 16 | Face << 24);
        hash.Add(HairStyle | HairColor << 8 | FacialHair << 16);
        hash.Add(CustomDisplay0 | CustomDisplay1 << 8 | CustomDisplay2 << 16);
        hash.Add(Helm);
        hash.Add(Shoulder);
        hash.Add(Shirt);
        hash.Add(Chest);
        hash.Add(Belt);
        hash.Add(Legs);
        hash.Add(Boots);
        hash.Add(Wrist);
        hash.Add(Gloves);
        hash.Add(Tabard);
        hash.Add(Cape);
        hash.Add(Look);
        return hash.ToHashCode();
    }

    public static bool operator ==(CharacterAppearance left, CharacterAppearance right) => left.Equals(right);
    public static bool operator !=(CharacterAppearance left, CharacterAppearance right) => !left.Equals(right);
}
