using WDE.Common.DBC;
using WDE.Common.MPQ;

namespace WDE.MpqReader.DBC;

public ref struct CharHairGeosets
{
    public readonly uint Id;
    public readonly int RaceID;
    public readonly int SexId;
    public readonly int VariationId;
    public readonly int VariationType;
    public readonly int GeosetId;
    public readonly int GeosetType;
    public readonly int ShowScalp; // bald
    /// <summary>Newer clients: of which color of the skin the row is, -1 = of any</summary>
    public readonly int ColorIndex = -1;
    /// <summary>Newer clients: the part is not in the model of the character but in this one, which is worn with
    /// it and moves by its bones (horns, blindfolds...). 0 = it is in the character itself.</summary>
    public readonly uint CustomGeoFile;

    /// <summary>VariationType of the rows of the hair in the clients which have more kinds than the hair</summary>
    public const int HairOfNewerClients = 3;
    /// <summary>VariationType of the first of the three looks which only some classes have (demon hunters: tattoos,
    /// horns, blindfold): the others follow it</summary>
    public const int FirstCustomDisplay = 5;

    public CharHairGeosets(IDbcIterator dbcIterator, GameFilesVersion version)
    {
        Id = dbcIterator.GetUInt(0);
        RaceID = dbcIterator.GetInt(1);
        SexId = dbcIterator.GetInt(2);
        VariationId = dbcIterator.GetInt(3);
        if (version == GameFilesVersion.Mop_5_4_8)
        {
            VariationType = dbcIterator.GetInt(4);
            GeosetId = dbcIterator.GetInt(5);
            GeosetType = dbcIterator.GetInt(6);
            ShowScalp = dbcIterator.GetInt(7);
        }
        else
        {
            GeosetId = dbcIterator.GetInt(4);
            ShowScalp = dbcIterator.GetInt(5);
        }
    }
    
    public CharHairGeosets(IWdcIterator dbcIterator)
    {
        Id = (uint)dbcIterator.Id;
        RaceID = dbcIterator.GetByte("RaceID");
        SexId = dbcIterator.GetByte("SexID");
        VariationId = dbcIterator.GetByte("VariationID");
        VariationType = dbcIterator.GetByte("VariationType");
        GeosetId = dbcIterator.GetByte("GeosetID");
        GeosetType = dbcIterator.GetByte("GeosetType");
        ShowScalp = dbcIterator.GetByte("Showscalp");
        ColorIndex = dbcIterator.GetSByte("ColorIndex");
        int file = dbcIterator.GetInt("HdCustomGeoFileDataID");
        if (file <= 0)
            file = dbcIterator.GetInt("CustomGeoFileDataID");
        CustomGeoFile = file > 0 ? (uint)file : 0;
    }

    public CharHairGeosets()
    {
        Id = 0;
        RaceID = 0;
        SexId = 0;
        VariationId = 0;
        GeosetId = 0;
        ShowScalp = 0;
    }

    public static CharHairGeosets Empty => new CharHairGeosets();
}