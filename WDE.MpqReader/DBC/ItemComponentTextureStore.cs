using WDE.Common.DBC;

namespace WDE.MpqReader.DBC;

/// <summary>
/// The textures which worn items paint on the body, in the clients which keep them in tables of their own
/// rather than as names in ItemDisplayInfo: per item display and part of the body, one file for each sex.
/// </summary>
public class ItemComponentTextureStore
{
    private readonly Dictionary<ulong, (int Male, int Female)> textures = new();

    public bool IsEmpty => textures.Count == 0;

    public ItemComponentTextureStore()
    {
    }

    /// <param name="materials">ItemDisplayInfoMaterialRes: which material an item has for a part of the body</param>
    /// <param name="files">TextureFileData: the files of a material</param>
    /// <param name="components">ComponentTextureFileData: for which sex a file is</param>
    public ItemComponentTextureStore(IWDC materials, IWDC files, IWDC components)
    {
        var sexOfFile = new Dictionary<int, byte>((int)components.RecordCount);
        foreach (var row in components)
            sexOfFile[row.Id] = row.GetByte("GenderIndex");

        var filesOfMaterial = new Dictionary<int, (int Male, int Female)>((int)components.RecordCount);
        foreach (var row in files)
        {
            // only the picture of the material: its other files are the shine and the glow which go with it
            if (row.GetByte("UsageType") != 0 || !sexOfFile.TryGetValue(row.Id, out var sex))
                continue;
            var material = row.GetInt("MaterialResourcesID");
            filesOfMaterial.TryGetValue(material, out var pair);
            // 0 = male, 1 = female, the rest is for both and gives way to a file of the sex
            if (sex == 0)
                pair.Male = row.Id;
            else if (sex == 1)
                pair.Female = row.Id;
            else
            {
                if (pair.Male == 0)
                    pair.Male = row.Id;
                if (pair.Female == 0)
                    pair.Female = row.Id;
            }
            filesOfMaterial[material] = pair;
        }

        textures.EnsureCapacity((int)materials.RecordCount);
        foreach (var row in materials)
        {
            var section = row.GetByte("ComponentSection");
            if (filesOfMaterial.TryGetValue(row.GetInt("MaterialResourcesID"), out var pair))
                textures[Key(row.GetUInt("ItemDisplayInfoID"), section)] = pair;
        }
    }

    private static ulong Key(uint itemDisplayId, int section) => ((ulong)itemDisplayId << 8) | (uint)section;

    /// <summary>The file which the item paints on a part of the body (0-7, arm upper to foot) of a character of
    /// the sex, 0 when it paints nothing there.</summary>
    public int GetTexture(uint itemDisplayId, int section, int sex)
    {
        if (!textures.TryGetValue(Key(itemDisplayId, section), out var pair))
            return 0;
        return sex == 1 ? pair.Female : pair.Male;
    }
}
