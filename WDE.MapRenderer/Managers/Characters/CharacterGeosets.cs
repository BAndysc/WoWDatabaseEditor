using WDE.MpqReader.Structures;

namespace WDE.MapRenderer.Managers;

/// <summary>The geoset group values of a worn item (ItemDisplayInfo geosetGroup columns).</summary>
public struct ItemGeosetGroups
{
    public bool Worn;
    public int Group1;
    public int Group2;
    public int Group3;

    public ItemGeosetGroups(int group1, int group2, int group3)
    {
        Worn = true;
        Group1 = group1;
        Group2 = group2;
        Group3 = group3;
    }
}

/// <summary>What decides the visible submeshes of a character model, already looked up in the client data.</summary>
public struct CharacterGeosetInput
{
    public int Race;
    // CharHairGeosets row of the hair style
    public bool HairKnown;
    public int HairGeoset;
    public bool HairShowsScalp;
    // CharacterFacialHairStyles row of the facial hair style (five geoset columns)
    public bool FacialKnown;
    public int Facial1;
    public int Facial2;
    public int Facial3;
    public int Facial4;
    public int Facial5;
    public ItemGeosetGroups Helm;
    public ItemGeosetGroups Shoulder;
    public ItemGeosetGroups Shirt;
    public ItemGeosetGroups Chest;
    public ItemGeosetGroups Belt;
    public ItemGeosetGroups Legs;
    public ItemGeosetGroups Boots;
    public ItemGeosetGroups Gloves;
    public ItemGeosetGroups Cape;
    public ItemGeosetGroups Tabard;
    // the chest, bracers or gloves have a texture for the lower arm, so nothing of the shirt is seen there
    public bool LowerArmCovered;
    // HelmetGeosetVisData row of the helm for the sex of the character: per geoset group a mask of races
    public bool HasHelmetVis;
    public uint HelmetHidesHair;
    public uint HelmetHidesFacial1;
    public uint HelmetHidesFacial2;
    public uint HelmetHidesFacial3;
    public uint HelmetHidesEars;
    public uint HelmetHidesMisc;
    public uint HelmetHidesEyes;
}

/// <summary>
/// Picks the submeshes (geosets) of a character model. A geoset id is group * 100 + variant and one
/// variant of every group is shown.
/// Format description: wowdev.wiki (Character_Customization, DB/ItemDisplayInfo, DB/CharacterFacialHairStyles,
/// DB/HelmetGeosetVisData).
/// </summary>
public static class CharacterGeosets
{
    /// <summary>The groups up to <see cref="FirstNewerGroup"/> are those of all the clients; the newer clients have
    /// more (the face, the eyes, tusks, horns...) which only the look of the character decides.</summary>
    public const int GroupCount = 64;
    public const int FirstNewerGroup = 29;

    public const int Hair = 0;
    public const int Facial1 = 1;
    public const int Facial2 = 2;
    public const int Facial3 = 3;
    public const int Gloves = 4;
    public const int Boots = 5;
    public const int Tail = 6;
    public const int Ears = 7;
    public const int Sleeves = 8;
    public const int LegCuffs = 9;
    public const int Chest = 10;
    public const int Pants = 11;
    public const int Tabard = 12;
    public const int Trousers = 13;
    public const int Loincloth = 14;
    public const int Cloak = 15;
    public const int FacialJewelry = 16;
    public const int EyeGlow = 17;
    public const int Belt = 18;
    public const int Bone = 19;
    public const int Feet = 20;
    public const int Head = 21;
    public const int Torso = 22;
    public const int HandAttachments = 23;
    public const int HeadAttachments = 24;
    public const int Blindfolds = 25;
    public const int Shoulders = 26;
    public const int Helm = 27;
    public const int ArmUpper = 28;
    public const int Face = 32;

    // the first variant of the face is only what is left of it under a helmet
    private const int CoveredFace = Face * 100 + 1;
    private const int WholeFace = Face * 100 + 2;
    // the head of the races which came later is whole without a hair style, and their part 1 is a hair style
    private const int FirstRaceWithWholeHead = 52;

    /// <summary>Fills <paramref name="groups"/> (<see cref="GroupCount"/> entries) with the geoset id shown per group.</summary>
    public static void Compute(in CharacterGeosetInput input, Span<int> groups)
    {
        // the look of a naked character: bare hands, feet and legs, ears, nothing else
        groups[Hair] = !input.HairKnown || (input.HairShowsScalp && input.HairGeoset == 0) ? 1 : input.HairGeoset;
        groups[Facial1] = 100;
        groups[Facial2] = 200;
        groups[Facial3] = 300;
        groups[Gloves] = 401;
        groups[Boots] = 501;
        groups[Tail] = 600;
        groups[Ears] = 702;
        groups[Sleeves] = 801;
        groups[LegCuffs] = 901;
        groups[Chest] = 1001;
        groups[Pants] = 1101;
        groups[Tabard] = 1201;
        groups[Trousers] = 1301;
        groups[Loincloth] = 1400;
        groups[Cloak] = 1501;
        groups[FacialJewelry] = 1600;
        groups[EyeGlow] = 1700;
        groups[Belt] = 1801;
        groups[Bone] = 1900;
        groups[Feet] = 2001;
        groups[Head] = 2101;
        groups[Torso] = 2201;
        groups[HandAttachments] = 2301;
        groups[HeadAttachments] = 2400;
        groups[Blindfolds] = 2500;
        groups[Shoulders] = 2600;
        groups[Helm] = 2701;
        groups[ArmUpper] = 2801;
        // of the newer groups the first variant, e.g. the eyes: a look says which one when it has another
        for (int group = FirstNewerGroup; group < GroupCount; ++group)
            groups[group] = group * 100 + 1;
        groups[Face] = WholeFace;

        if (input.FacialKnown)
        {
            // the columns are in the order of the groups 100, 300, 200, 1600, 1700
            groups[Facial1] += input.Facial1;
            groups[Facial3] += input.Facial2;
            groups[Facial2] += input.Facial3;
            groups[FacialJewelry] += input.Facial4;
            groups[EyeGlow] += input.Facial5;
        }

        if (input.Helm.Worn)
        {
            groups[Helm] = 2702 + input.Helm.Group1;
            groups[Head] = 2101 + input.Helm.Group2;
        }

        if (input.Shoulder.Worn)
            groups[Shoulders] = 2601 + input.Shoulder.Group1;

        if (input.Boots.Worn)
            groups[Feet] = 2002 + input.Boots.Group2;

        // sleeves: wide gloves > chest > shirt, which shows only on a bare arm
        if (input.Gloves.Group1 == 0 && input.Chest.Group1 > 0)
            groups[Sleeves] = 801 + input.Chest.Group1;
        else if (!input.LowerArmCovered && input.Shirt.Group1 > 0)
            groups[Sleeves] = 801 + input.Shirt.Group1;

        // the lower body: a robe hides everything below it, a skirt leaves only what is worn over it
        bool robe = input.Chest.Group3 > 0;
        bool skirt = !robe && input.Legs.Group3 > 0;
        bool tabard = false;
        if (robe || skirt)
        {
            groups[Trousers] = 1301 + (robe ? input.Chest.Group3 : input.Legs.Group3);
            groups[Boots] = 500;
            groups[Pants] = 1100;
        }
        else
        {
            if (input.Boots.Group1 > 0)
                groups[Boots] = 501 + input.Boots.Group1;
            else
                groups[LegCuffs] = 901 + input.Legs.Group2;

            tabard = input.Tabard.Group1 > 0;
            if (tabard)
                groups[Tabard] = 1201 + input.Tabard.Group1;
        }

        if (!robe)
        {
            // the lower edge of the shirt
            if (!tabard)
                groups[Chest] = 1001 + input.Shirt.Group2;

            if (input.Legs.Group1 > 2)
            {
                // a legs model of its own, in place of the plain legs
                groups[Trousers] = 1300;
                groups[Pants] = 1101 + input.Legs.Group1;
            }
            else if (input.Legs.Group1 > 0 && !tabard)
                groups[Pants] = 1101 + input.Legs.Group1;
        }

        if (input.Gloves.Worn)
        {
            groups[Gloves] = 401 + input.Gloves.Group1;
            groups[HandAttachments] = 2301 + input.Gloves.Group2;
        }

        if (input.Cape.Worn)
            groups[Cloak] = 1501 + input.Cape.Group1;

        if (input.Belt.Worn)
            groups[Belt] = 1801 + input.Belt.Group1;

        if (input.Helm.Worn && input.HasHelmetVis && input.Race is >= 0 and < 32)
        {
            // a set race bit puts the group back to its "nothing" variant
            uint raceBit = 1u << input.Race;
            if ((input.HelmetHidesHair & raceBit) != 0)
                groups[Hair] = 1;
            if ((input.HelmetHidesFacial1 & raceBit) != 0)
                groups[Facial1] = 101;
            if ((input.HelmetHidesFacial2 & raceBit) != 0)
                groups[Facial2] = 201;
            if ((input.HelmetHidesFacial3 & raceBit) != 0)
                groups[Facial3] = 301;
            if ((input.HelmetHidesEars & raceBit) != 0)
                groups[Ears] = 701;
            if ((input.HelmetHidesMisc & raceBit) != 0)
                groups[FacialJewelry] = 1601;
            if ((input.HelmetHidesEyes & raceBit) != 0)
                groups[EyeGlow] = 1701;
        }
    }

    /// <summary>A look without hair says 0, but the top of the head can be a part as well: the one of the bald.
    /// True = it was added; <see cref="UncoverWholeHead"/> takes it away from a model which doesn't need it.</summary>
    public static bool CoverBaldHead(Span<int> groups, int race)
    {
        if (groups[Hair] != 0 || race >= FirstRaceWithWholeHead)
            return false;
        groups[Hair] = 1;
        return true;
    }

    /// <summary>Takes the part of the bald away when the whole face is shown and has no hole at the top: both would be
    /// in the same place and flicker.</summary>
    public static void UncoverWholeHead(Span<int> groups, M2 model, M2Skin skin)
    {
        if (groups[Hair] == 1 && groups[Face] == WholeFace &&
            SkullShape.IsClosed(SkullShape.GetTriangles(model, skin, 1), SkullShape.GetTriangles(model, skin, WholeFace)))
            groups[Hair] = 0;
    }

    /// <summary>For a model which has only one face and nothing for under a helmet.</summary>
    /// <param name="groups">the part shown of every group</param>
    /// <param name="skin">the parts which the model has</param>
    public static void FitFace(Span<int> groups, M2Skin skin)
    {
        if (groups[Face] is not (CoveredFace or WholeFace))
            return;
        for (int i = 0; i < skin.SubMeshes.Length; ++i)
            if (skin.SubMeshes[i].skinSectionId == WholeFace)
                return;
        groups[Face]--;
    }

    /// <summary>Takes away what is not seen under a helmet.</summary>
    /// <param name="groups">the part shown of every group</param>
    /// <param name="hidden">a bit for every group which is hidden</param>
    public static void Hide(Span<int> groups, ulong hidden)
    {
        for (int group = 0; group < groups.Length && hidden >> group != 0; ++group)
        {
            if ((hidden >> group & 1) == 0)
                continue;
            // under the hair is the bare head, of the face its edge is left, the other groups of old have a variant with nothing in it
            groups[group] = group is < FirstNewerGroup or Face ? group * 100 + 1 : group * 100;
        }
    }

    /// <summary>Whether the submesh with this geoset id is drawn.</summary>
    public static bool IsActive(ReadOnlySpan<int> groups, int geosetId)
    {
        if (geosetId == 0)
            return true; // the body
        int group = geosetId / 100;
        return (uint)group < GroupCount && groups[group] == geosetId;
    }
}
