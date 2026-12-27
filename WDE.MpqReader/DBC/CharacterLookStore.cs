using WDE.Common.DBC;

namespace WDE.MpqReader.DBC;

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
    // by the layout of the textures of a model and where a texture goes: the kind of texture of the model (as M2
    // names them) which it becomes
    private readonly Dictionary<long, int> textureTypes = new();
    private readonly Dictionary<int, int> layoutOfRaceAndSex = new();

    public bool IsEmpty => choices.Length == 0;

    public CharacterLookStore()
    {
    }

    public CharacterLookStore(IWDC options, IWDC elementRows, IWDC geosets, IWDC materials, IWDC layers, IWDC raceModels,
        IWDC models, TextureFileDataStore textureFiles)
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

        foreach (var row in layers)
        {
            int layout = row.GetInt("CharComponentTextureLayoutsID");
            int type = row.GetInt("TextureType");
            for (int i = 0; i < 2; ++i)
            {
                int target = row.GetInt("ChrModelTextureTargetID", i);
                if (target != 0)
                    textureTypes.TryAdd(Key(layout, target), type);
            }
        }

        var layoutOfModel = new Dictionary<int, int>((int)models.RecordCount);
        foreach (var row in models)
            layoutOfModel[row.Id] = row.GetInt("CharComponentTextureLayoutID");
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
            if (layoutOfModel.TryGetValue(model.Model, out var layout))
                layoutOfRaceAndSex[key] = layout;
        }
    }

    private static long Key(int layout, int target) => ((long)layout << 32) | (uint)target;

    private static int RaceAndSex(int race, int sex) => race << 8 | sex;

    private bool IsChosen(uint look, int choice)
    {
        if (!choicesOfLook.TryGetValue(look, out var range))
            return false;
        for (int i = range.Start; i < range.Start + range.Count; ++i)
            if (choices[i] == choice)
                return true;
        return false;
    }

    /// <summary>The parts of the model and the textures of a look (a row of CreatureDisplayInfoExtra).</summary>
    /// <param name="geosets">by the group of the part: the part to show (group * 100 + variant); the groups which
    /// the look says nothing about are left as they are</param>
    /// <param name="textures">by the kind of texture of the model: the file to use; left as they are likewise</param>
    /// <returns>false when nothing is known about the look</returns>
    public bool Apply(uint look, int race, int sex, Span<int> geosets, Span<uint> textures)
    {
        if (!choicesOfLook.TryGetValue(look, out var chosen))
            return false;
        layoutOfRaceAndSex.TryGetValue(RaceAndSex(race, sex), out var layout);
        for (int c = chosen.Start; c < chosen.Start + chosen.Count; ++c)
        {
            if (!elementsOfChoice.TryGetValue(choices[c], out var range))
                continue;
            for (int i = range.Start; i < range.Start + range.Count; ++i)
            {
                ref readonly var element = ref elements[i];
                if (element.Related != 0 && !IsChosen(look, element.Related))
                    continue;
                if (element.Geoset >= 0 && element.Geoset / 100 < geosets.Length)
                    geosets[element.Geoset / 100] = element.Geoset;
                if (element.Target != 0 && textureTypes.TryGetValue(Key(layout, element.Target), out var type) &&
                    (uint)type < (uint)textures.Length)
                    textures[type] = element.File;
            }
        }
        return true;
    }
}
