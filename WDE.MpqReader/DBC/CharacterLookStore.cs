using WDE.Common.DBC;

namespace WDE.MpqReader.DBC;

/// <summary>A picture which is painted on the skin of a character</summary>
/// <param name="File">its number</param>
/// <param name="Order">the lower ones are painted first</param>
/// <param name="Blend">ChrModelTextureLayer.BlendMode</param>
/// <param name="Place">the part of the skin it covers</param>
public readonly record struct CharacterSkinLayer(uint File, int Order, int Blend, CharacterSkinPlace Place);

/// <summary>A rectangle of the skin of a character in 1/256 of its height (a skin can be wider than it is high);
/// no width = all of the skin</summary>
public readonly record struct CharacterSkinPlace(int X, int Y, int Width, int Height)
{
    public bool IsWhole => Width == 0;
}

/// <summary>
/// How the creatures which look like characters look, in the clients where a look is a list of choices (a style of
/// hair, a color of hair, tusks...) and a choice is a list of parts of the model to show and of textures to use.
/// Tables: CreatureDisplayInfoOption, ChrCustomizationElement, ChrCustomizationGeoset, ChrCustomizationMaterial,
/// ChrModelTextureLayer, ChrRaceXChrModel, ChrModel.
/// </summary>
public class CharacterLookStore
{
    /// <summary>What a choice brings: a part of the model, a texture, or both</summary>
    private struct Element
    {
        public int Choice;
        // only together with this other choice, 0 = always
        public int Related;
        // the part of the model as group * 100 + variant, -1 = none
        public int Geoset;
        // where the texture goes (ChrModelTextureTarget), 0 = no texture
        public int Target;
        public uint File;
    }

    private readonly Dictionary<uint, (int Start, int Count)> choicesOfLook = new();
    private readonly int[] choices = Array.Empty<int>();
    private readonly Dictionary<int, (int Start, int Count)> elementsOfChoice = new();
    private readonly Element[] elements = Array.Empty<Element>();
    /// <summary>How a texture which goes to a place of a model is used</summary>
    private struct Layer
    {
        // the kind of texture of the model (as M2 names them) which it becomes
        public int TextureType;
        // the lower ones are painted first
        public int Order;
        public int Blend;
        public CharacterSkinPlace Place;
    }

    // by the layout of the textures of a model and where a texture goes
    private readonly Dictionary<long, Layer> layers = new();
    // what can be chosen for a model, the oldest options first
    private readonly Dictionary<int, List<(int Id, int Kind, int[] Choices)>> optionsOfModel = new();
    private readonly Dictionary<int, (int Model, int Layout, uint Display)> modelOfRaceAndSex = new();

    // ChrCustomizationOption.ChrCustomizationID: what the numbers of the older clients were
    private const int KindSkin = 1, KindFace = 2, KindHairStyle = 3, KindHairColor = 4, KindFacialHair = 5,
        KindTattoo = 6, KindHorns = 7, KindBlindfold = 8;
    private const int KindsOfOldNumbers = 9;

    public bool IsEmpty => choices.Length == 0;

    public CharacterLookStore()
    {
    }

    /// <param name="modelOptions">ChrCustomizationOption and ChrCustomizationChoice, which only the players need: how
    /// a creature looks is known without them</param>
    public CharacterLookStore(IWDC options, IWDC elementRows, IWDC geosets, IWDC materials, IWDC layers, IWDC raceModels,
        IWDC models, TextureFileDataStore textureFiles, IWDC? modelOptions = null, IWDC? optionChoices = null,
        IWDC? textureLayouts = null, IWDC? sections = null)
    {
        var pairs = new List<(uint Look, int Choice)>((int)options.RecordCount);
        foreach (var row in options)
            pairs.Add((row.GetUInt("CreatureDisplayInfoExtraID"), row.GetInt("ChrCustomizationChoiceID")));
        pairs.Sort(static (a, b) => a.Look.CompareTo(b.Look));
        choices = new int[pairs.Count];
        for (int i = 0; i < pairs.Count; ++i)
        {
            choices[i] = pairs[i].Choice;
            choicesOfLook[pairs[i].Look] = choicesOfLook.TryGetValue(pairs[i].Look, out var range) ? (range.Start, range.Count + 1) : (i, 1);
        }

        var geosetOf = new Dictionary<int, int>((int)geosets.RecordCount);
        foreach (var row in geosets)
            geosetOf[row.Id] = row.GetInt("GeosetType") * 100 + row.GetInt("GeosetID");

        var materialOf = new Dictionary<int, (int Target, uint File)>((int)materials.RecordCount);
        foreach (var row in materials)
        {
            uint file = 0;
            unsafe
            {
                if (textureFiles.TryGetValue(row.GetInt("MaterialResourcesID"), out var data))
                    file = (uint)data->FileData;
            }
            materialOf[row.Id] = (row.GetInt("ChrModelTextureTargetID"), file);
        }

        var all = new List<Element>((int)elementRows.RecordCount);
        foreach (var row in elementRows)
        {
            var element = new Element
            {
                Choice = row.GetInt("ChrCustomizationChoiceID"),
                Related = row.GetInt("RelatedChrCustomizationChoiceID"),
                Geoset = geosetOf.TryGetValue(row.GetInt("ChrCustomizationGeosetID"), out var geoset) ? geoset : -1
            };
            if (materialOf.TryGetValue(row.GetInt("ChrCustomizationMaterialID"), out var material) && material.File != 0)
            {
                element.Target = material.Target;
                element.File = material.File;
            }
            if (element.Geoset >= 0 || element.Target != 0)
                all.Add(element);
        }
        all.Sort(static (a, b) => a.Choice.CompareTo(b.Choice));
        elements = all.ToArray();
        for (int i = 0; i < elements.Length; ++i)
        {
            int choice = elements[i].Choice;
            elementsOfChoice[choice] = elementsOfChoice.TryGetValue(choice, out var range) ? (range.Start, range.Count + 1) : (i, 1);
        }

        var heights = new Dictionary<int, int>();
        if (textureLayouts != null)
            foreach (var row in textureLayouts)
                heights[row.Id] = row.GetInt("Height");
        // by the layout and the number of the section
        var places = new Dictionary<long, CharacterSkinPlace>();
        if (sections != null)
        {
            foreach (var row in sections)
            {
                int layout = row.GetInt("CharComponentTextureLayoutID");
                if (heights.TryGetValue(layout, out int height) && height > 0)
                    places[Key(layout, row.GetInt("SectionType"))] = new CharacterSkinPlace(row.GetInt("X") * 256 / height,
                        row.GetInt("Y") * 256 / height, row.GetInt("Width") * 256 / height, row.GetInt("Height") * 256 / height);
            }
        }

        foreach (var row in layers)
        {
            int layout = row.GetInt("CharComponentTextureLayoutsID");
            var layer = new Layer
            {
                TextureType = row.GetInt("TextureType"), Order = row.GetInt("Layer"), Blend = row.GetInt("BlendMode")
            };
            // a layer which is not for all of the skin names its section by a bit
            int section = row.GetInt("TextureSectionTypeBitMask");
            if (section != -1 && section != 0)
                places.TryGetValue(Key(layout, System.Numerics.BitOperations.TrailingZeroCount(section)), out layer.Place);
            for (int i = 0; i < 2; ++i)
            {
                int target = row.GetInt("ChrModelTextureTargetID", i);
                if (target != 0)
                    this.layers.TryAdd(Key(layout, target), layer);
            }
        }

        var layoutOfModel = new Dictionary<int, (int Layout, uint Display)>((int)models.RecordCount);
        foreach (var row in models)
            layoutOfModel[row.Id] = (row.GetInt("CharComponentTextureLayoutID"), row.GetUInt("DisplayID"));
        // a race can have a few models for a sex (another shape of it): the first one is the usual
        var firstModel = new Dictionary<int, (int Row, int Model)>();
        foreach (var row in raceModels)
        {
            int key = RaceAndSex(row.GetInt("ChrRacesID"), row.GetInt("Sex"));
            if (!firstModel.TryGetValue(key, out var known) || row.Id < known.Row)
                firstModel[key] = (row.Id, row.GetInt("ChrModelID"));
        }
        foreach (var (key, model) in firstModel)
        {
            if (layoutOfModel.TryGetValue(model.Model, out var known))
                modelOfRaceAndSex[key] = (model.Model, known.Layout, known.Display);
        }

        if (modelOptions != null && optionChoices != null)
            ReadOptions(modelOptions, optionChoices);
    }

    private void ReadOptions(IWDC modelOptions, IWDC optionChoices)
    {
        var choicesOfOption = new Dictionary<int, List<(int Order, int Id)>>();
        foreach (var row in optionChoices)
        {
            int option = row.GetInt("ChrCustomizationOptionID");
            if (!choicesOfOption.TryGetValue(option, out var list))
                choicesOfOption[option] = list = new();
            list.Add((row.GetInt("OrderIndex"), row.Id));
        }
        foreach (var row in modelOptions)
        {
            // an option which not everybody has is not a part of the usual look
            if (row.GetInt("Requirement") != 0 || !choicesOfOption.TryGetValue(row.Id, out var list))
                continue;
            list.Sort();
            // without a choice of number 0 the usual look has none of it (e.g. the markings of night elves)
            int kind = row.GetInt("ChrCustomizationID");
            if (list[0].Order != 0 && kind is < KindSkin or > KindFacialHair)
                continue;
            var ids = new int[list.Count];
            for (int i = 0; i < ids.Length; ++i)
                ids[i] = list[i].Id;
            int model = row.GetInt("ChrModelID");
            if (!optionsOfModel.TryGetValue(model, out var ofModel))
                optionsOfModel[model] = ofModel = new();
            ofModel.Add((row.Id, kind, ids));
        }
        foreach (var ofModel in optionsOfModel.Values)
            ofModel.Sort(static (a, b) => a.Id.CompareTo(b.Id));
    }

    /// <summary>The display (CreatureDisplayInfo) of the characters of a race, 0 when it has none</summary>
    public uint GetDisplay(int race, int sex) => modelOfRaceAndSex.TryGetValue(RaceAndSex(race, sex), out var model) ? model.Display : 0;

    /// <summary>Race, sex and display of every playable model</summary>
    public IEnumerable<(int Race, int Sex, uint Display)> Models
    {
        get
        {
            foreach (var (key, model) in modelOfRaceAndSex)
                yield return (key >> 8, key & 0xFF, model.Display);
        }
    }

    /// <summary>The choices of a creature (a row of CreatureDisplayInfoExtra), empty when nothing is known.</summary>
    public ReadOnlySpan<int> GetChoices(uint look) =>
        choicesOfLook.TryGetValue(look, out var range) ? choices.AsSpan(range.Start, range.Count) : default;

    /// <summary>The choices of a player who is told by the numbers of the older clients. What those didn't have (the
    /// color of the eyes, the shape of the face...) is the first of its kind.</summary>
    /// <param name="numbers">skin, face, hair style, hair color, facial hair, tattoo, horns, blindfold</param>
    public int[] GetChoices(int race, int sex, ReadOnlySpan<byte> numbers)
    {
        if (!modelOfRaceAndSex.TryGetValue(RaceAndSex(race, sex), out var model) || !optionsOfModel.TryGetValue(model.Model, out var options))
            return Array.Empty<int>();
        var result = new int[options.Count];
        Span<bool> used = stackalloc bool[KindsOfOldNumbers];
        used.Clear();
        for (int i = 0; i < result.Length; ++i)
        {
            var (_, kind, ids) = options[i];
            int number = 0;
            // a few options can be of one kind (the beard and the mustache): the number is that of the first
            if (kind is >= KindSkin and < KindsOfOldNumbers && !used[kind])
            {
                used[kind] = true;
                if (kind - 1 < numbers.Length)
                    number = numbers[kind - 1];
            }
            result[i] = ids[number < ids.Length ? number : 0];
        }
        return result;
    }

    private static long Key(int layout, int target) => ((long)layout << 32) | (uint)target;

    // M2 texture type of the skin: it is painted of many files
    private const int SkinTexture = 1;

    private static int RaceAndSex(int race, int sex) => race << 8 | sex;

    /// <summary>The parts of the model and the textures of a look (a row of CreatureDisplayInfoExtra).</summary>
    /// <param name="geosets">by the group of the part: the part to show (group * 100 + variant); the groups which
    /// the look says nothing about are left as they are</param>
    /// <param name="textures">by the kind of texture of the model: the file to use; left as they are likewise</param>
    /// <returns>false when nothing is known about the look</returns>
    public bool Apply(uint look, int race, int sex, Span<int> geosets, Span<uint> textures)
    {
        var chosen = GetChoices(look);
        if (chosen.IsEmpty)
            return false;
        Apply(chosen, race, sex, geosets, textures, null);
        return true;
    }

    /// <summary>The parts of the model and the textures of a list of choices.</summary>
    /// <param name="skin">gets what the skin is painted of, in the order of painting; null = it is not asked for</param>
    public void Apply(ReadOnlySpan<int> chosen, int race, int sex, Span<int> geosets, Span<uint> textures, List<CharacterSkinLayer>? skin)
    {
        modelOfRaceAndSex.TryGetValue(RaceAndSex(race, sex), out var model);
        foreach (int choice in chosen)
        {
            if (!elementsOfChoice.TryGetValue(choice, out var range))
                continue;
            for (int i = range.Start; i < range.Start + range.Count; ++i)
            {
                ref readonly var element = ref elements[i];
                if (element.Related != 0 && chosen.IndexOf(element.Related) < 0)
                    continue;
                if (element.Geoset >= 0 && element.Geoset / 100 < geosets.Length)
                    geosets[element.Geoset / 100] = element.Geoset;
                if (element.Target == 0 || !layers.TryGetValue(Key(model.Layout, element.Target), out var layer))
                    continue;
                if (layer.TextureType == SkinTexture)
                    skin?.Add(new CharacterSkinLayer(element.File, layer.Order, layer.Blend, layer.Place));
                else if ((uint)layer.TextureType < (uint)textures.Length)
                    textures[layer.TextureType] = element.File;
            }
        }
        skin?.Sort(static (a, b) => a.Order.CompareTo(b.Order));
    }
}
