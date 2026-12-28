using NUnit.Framework;
using WDE.Common.Database;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Test.Extraction;

public class SpokenLanguagesTests
{
    [TestCase(1, CharacterRaces.Human)]
    [TestCase(26, CharacterRaces.PandarenHorde)]
    [TestCase(32, CharacterRaces.KulTiran)]
    [TestCase(35, CharacterRaces.Vulpera)]
    [TestCase(0, CharacterRaces.None)]
    public void TheNumbersAreTheOnesOfTheClient(byte id, CharacterRaces race) => Assert.That(SpokenLanguages.RaceOf(id), Is.EqualTo(race));

    [TestCase(SpokenLanguage.Common, CharacterRaces.Orc, false)]
    [TestCase(SpokenLanguage.Common, CharacterRaces.Gnome, true)]
    [TestCase(SpokenLanguage.Orcish, CharacterRaces.Gnome, false)]
    [TestCase(SpokenLanguage.Darnassian, CharacterRaces.Tauren, false)]
    [TestCase(SpokenLanguage.Darnassian, CharacterRaces.NightElf, true)]
    [TestCase(SpokenLanguage.Darnassian, CharacterRaces.None, false, Description = "most players don't speak it")]
    [TestCase(SpokenLanguage.Gutterspeak, CharacterRaces.Orc, false, Description = "of the same faction")]
    [TestCase((SpokenLanguage)11, CharacterRaces.Orc, true, Description = "of no race")]
    [TestCase(SpokenLanguage.Universal, CharacterRaces.Gnome, true)]
    [TestCase(SpokenLanguage.Orcish, CharacterRaces.None, true, Description = "not known")]
    public void OnlyTheLanguageOfOthersIsNotUnderstood(SpokenLanguage language, CharacterRaces race, bool isUnderstood) =>
        Assert.That(SpokenLanguages.IsUnderstood(language, race), Is.EqualTo(isUnderstood));
}
