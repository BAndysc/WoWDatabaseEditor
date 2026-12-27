using ProtoZeroSharp;
using WDE.Common.DBC;

namespace WDE.MpqReader.DBC;

public ref struct ChrRaces
{
    public readonly uint Id;
    public readonly int Flags;
    // public readonly int FactionID;
    // public readonly int ExplorationSoundID;
    public readonly int MaleDisplayId;
    public readonly int FemaleDisplayId;
    /// <summary>The models which newer clients show for the race (0 = the same). The old displays are still what a
    /// server sends, but their models are only what is left of them: the bones don't hold together any more.</summary>
    public readonly int HighResMaleDisplayId;
    public readonly int HighResFemaleDisplayId;
    public readonly ManagedString ClientPrefix;
    // public readonly int BaseLanguage;
    // public readonly int CreatureType;
    // public readonly int ResSicknessSpellID;
    // public readonly int SplashSoundID;
    // public readonly string ClientFilestring;
    // public readonly int CinematicSequenceID;
    // public readonly int Alliance;
    // public readonly string Name_Lang;
    // public readonly string Name_Female_Lang;
    // public readonly string Name_Male_Lang;
    // public readonly string FacialHairCustomization1;
    // public readonly string FacialHairCustomization2;
    // public readonly string HairCustomization;
    // public readonly int Required_Expansion;

    /// <summary>Hooves, claws...: the feet show also in boots</summary>
    public bool HasBareFeet => (Flags & 0x2) != 0;

    public ChrRaces(IDbcIterator dbcIterator, ref ArenaAllocator allocator)
    {
        Id = dbcIterator.GetUInt(0);
        Flags = dbcIterator.GetInt(1);
        // FactionID = dbcIterator.GetInt(2);
        // ExplorationSoundID = dbcIterator.GetInt(3);
        MaleDisplayId = dbcIterator.GetInt(4);
        FemaleDisplayId = dbcIterator.GetInt(5);
        ClientPrefix = ManagedString.Create(dbcIterator.GetString(6));
        // BaseLanguage = dbcIterator.GetInt(7);
        // CreatureType = dbcIterator.GetInt(8);
        // ResSicknessSpellID = dbcIterator.GetInt(9);
        // SplashSoundID = dbcIterator.GetInt(10);
        // ClientFilestring = dbcIterator.GetString(11);
        // CinematicSequenceID = dbcIterator.GetInt(12);
        // Alliance = dbcIterator.GetInt(13);
        // TODO : Name_Lang = dbcIterator.GetString(1);
        // TODO : Name_Female_Lang = dbcIterator.GetString(1);
        // TODO : Name_Male_Lang = dbcIterator.GetString(1);
        // TODO : FacialHairCustomization1 = dbcIterator.GetString(1);
        // TODO : FacialHairCustomization2 = dbcIterator.GetString(1);
        // TODO : HairCustomization = dbcIterator.GetString(1);
        // TODO : Required_Expansion = dbcIterator.GetInt(1);
    }

    public ChrRaces(IWdcIterator dbcIterator, ref ArenaAllocator allocator)
    {
        Id = (uint)dbcIterator.Id;
        Flags = dbcIterator.GetInt("Flags");
        ClientPrefix = ManagedString.Create(dbcIterator.GetString("ClientPrefix"));
        // (the newer clients have the models of a race in a table of their own)
        if (!dbcIterator.HasField("MaleDisplayID"))
            return;
        MaleDisplayId = dbcIterator.GetInt("MaleDisplayID");
        FemaleDisplayId = dbcIterator.GetInt("FemaleDisplayID");
        try
        {
            HighResMaleDisplayId = dbcIterator.GetInt("HighResMaleDisplayID");
            HighResFemaleDisplayId = dbcIterator.GetInt("HighResFemaleDisplayID");
        }
        catch (Exception)
        {
            // a client whose table doesn't have them
        }
    }

    public ChrRaces()
    {
        Id = 0;
        // Flags = 0;
        // FactionID = 0;
        // ExplorationSoundID = 0;
        MaleDisplayId = 0;
        FemaleDisplayId = 0;
        ClientPrefix = ManagedString.Empty;
        // BaseLanguage = 0;
        // CreatureType = 0;
        // ResSicknessSpellID = 0;
        // SplashSoundID = 0;
        // ClientFilestring = "";
        // CinematicSequenceID = 0;
        // Alliance = 0;
        // Name_Lang = "";
        // Name_Female_Lang = "";
        // Name_Male_Lang = "";
        // FacialHairCustomization1 = "";
        // FacialHairCustomization2 = "";
        // HairCustomization = "";
        // Required_Expansion = 0;
    }

    public static ChrRaces Empty => new ChrRaces();
}
