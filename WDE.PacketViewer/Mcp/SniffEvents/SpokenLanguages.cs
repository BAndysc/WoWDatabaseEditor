using System;
using WDE.Common.Database;

namespace WDE.PacketViewer.Mcp.SniffEvents;

/// <summary>The languages of chat packets which some players do not speak.</summary>
public enum SpokenLanguage
{
    Universal = 0,
    Orcish = 1,
    Darnassian = 2,
    Taurahe = 3,
    Dwarvish = 6,
    Common = 7,
    Thalassian = 10,
    Gnomish = 13,
    Troll = 14,
    Gutterspeak = 33,
    Draenei = 35,
    Worgen = 39,
    Goblin = 40
}

/// <summary>A player who does not speak the language gets a text of random words, which must not get into a script.</summary>
public static class SpokenLanguages
{
    /// <param name="language">of the line</param>
    /// <param name="race">of the player who hears it, None = the sniff begins after the login and does not tell</param>
    /// <returns>With an unknown race: false for the language of a single race, as most players do not speak it.</returns>
    public static bool IsUnderstood(SpokenLanguage language, CharacterRaces race) =>
        race == CharacterRaces.None ? !IsOfSingleRace(language) : (race & SpeakersOf(language)) != 0;

    /// <summary>The server puts random words in the place of the text, each with a space after it, and leaves out everything else.</summary>
    public static bool IsOfRandomWords(SpokenLanguage language, string text) =>
        language != SpokenLanguage.Universal && text.EndsWith(' ') && text.AsSpan().IndexOfAny(Punctuation) < 0;

    private const string Punctuation = ".,!?";

    private static bool IsOfSingleRace(SpokenLanguage language) => language is not (SpokenLanguage.Common or SpokenLanguage.Orcish) && Enum.IsDefined(language) && language != SpokenLanguage.Universal;

    private static CharacterRaces SpeakersOf(SpokenLanguage language) => language switch
    {
        SpokenLanguage.Common => ~CharacterRaces.AllHorde,
        SpokenLanguage.Orcish => ~CharacterRaces.AllAlliance,
        SpokenLanguage.Darnassian => CharacterRaces.NightElf,
        SpokenLanguage.Taurahe => CharacterRaces.Tauren | CharacterRaces.HighmountainTauren,
        SpokenLanguage.Dwarvish => CharacterRaces.Dwarf | CharacterRaces.DarkIronDwarf,
        SpokenLanguage.Thalassian => CharacterRaces.BloodElf | CharacterRaces.VoidElf | CharacterRaces.Nightborne,
        SpokenLanguage.Gnomish => CharacterRaces.Gnome | CharacterRaces.Mechagnome,
        SpokenLanguage.Troll => CharacterRaces.Troll | CharacterRaces.ZandalariTroll,
        SpokenLanguage.Gutterspeak => CharacterRaces.Undead,
        SpokenLanguage.Draenei => CharacterRaces.Draenei | CharacterRaces.LightforgedDraenei,
        SpokenLanguage.Worgen => CharacterRaces.Worgen,
        SpokenLanguage.Goblin => CharacterRaces.Goblin,
        _ => ~CharacterRaces.None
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
