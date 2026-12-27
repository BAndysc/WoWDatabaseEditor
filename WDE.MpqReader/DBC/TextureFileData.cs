using WDE.Common.DBC;

namespace WDE.MpqReader.DBC;

public ref struct TextureFileData
{
    public readonly int FileData;
    public readonly int MaterialId;
    /// <summary>What the file is of the material: 0 = its picture, the others are its shine, its glow...</summary>
    public readonly byte UsageType;

    public TextureFileData(IWdcIterator dbcIterator)
    {
        FileData = dbcIterator.Id;
        MaterialId = dbcIterator.GetInt("MaterialResourcesID");
        UsageType = dbcIterator.GetByte("UsageType");
    }
}