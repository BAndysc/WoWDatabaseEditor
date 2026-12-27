using WDE.Common.Database;

namespace WDE.PacketViewer.Mcp.SniffEvents;

/// <summary>The languages of chat packets which one faction does not speak.</summary>
public enum SpokenLanguage
{
    Universal = 0,
    Orcish = 1,
    Common = 7
}

/// <summary>A player who does not speak the language gets a text of random words, which must not get into a script.</summary>
public static class SpokenLanguages
{
    /// <param name="language">of the line</param>
    /// <param name="race">of the player who hears it</param>
    /// <returns>false only when it is sure: the other faction speaks it</returns>
    public static bool IsUnderstood(SpokenLanguage language, CharacterRaces race) => language switch
    {
        SpokenLanguage.Common => (race & CharacterRaces.AllHorde) == 0,
        SpokenLanguage.Orcish => (race & CharacterRaces.AllAlliance) == 0,
        _ => true
    };

    /// <summary>The bits do not follow the numbers of the races any more since Battle for Azeroth.</summary>
    /// <param name="id">as in the packets</param>
    public static CharacterRaces RaceOf(byte id) => id switch
    {
        0 => CharacterRaces.None,
        34 => CharacterRaces.DarkIronDwarf,
        35 => CharacterRaces.Vulpera,
        36 => CharacterRaces.MagharOrc,
        37 => CharacterRaces.Mechagnome,
        52 => CharacterRaces.DracthyrAlliance,
        70 => CharacterRaces.DracthyrHorde,
        <= 32 => (CharacterRaces)(1UL << (id - 1)),
        _ => CharacterRaces.None
    };
}
