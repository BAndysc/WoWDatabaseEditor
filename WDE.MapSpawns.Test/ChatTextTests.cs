using NUnit.Framework;
using WDE.SniffRenderer.Rendering;

namespace WDE.MapSpawns.Test;

public class ChatTextTests
{
    [TestCase("%s attempts to run away in fear!", false, "Gnoll attempts to run away in fear!")]
    [TestCase("Listen, $g pal:lady;, I don't want any trouble", false, "Listen, pal, I don't want any trouble")]
    [TestCase("Listen, $g pal:lady;, I don't want any trouble", true, "Listen, lady, I don't want any trouble")]
    [TestCase("While $n has brought the perpetrators", false, "While Bob has brought the perpetrators")]
    [TestCase("It costs 5$, 100% sure", false, "It costs 5$, 100% sure")]
    public void FillsPlaceholders(string text, bool female, string expected)
    {
        Assert.AreEqual(expected, ChatText.Fill(text, "Gnoll", "Bob", female));
    }

    [TestCase("Do something, you useless $r.", 3, 7, "Do something, you useless dwarf.")]
    [TestCase("A $R and a $C, here?", 22, 11, "A Worgen and a Druid, here?")]
    [TestCase("Well met, $c.", 4, 6, "Well met, death knight.")]
    [TestCase("Well met, $c the $r.", 0, 0, "Well met, $c the $r.")]
    [TestCase("Well met, $r.", 23, 1, "Well met, $r.")]
    public void FillsRaceAndClass(string text, int race, int @class, string expected)
    {
        Assert.AreEqual(expected, ChatText.Fill(text, "Gnoll", "Bob", false, race, @class));
    }
}
