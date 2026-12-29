using NUnit.Framework;
using WDE.PacketViewer.Extraction.Drafts;

namespace WDE.PacketViewer.Test.Extraction;

public class SceneTextTests
{
    [TestCase("Watch this, $r.", true)]
    [TestCase("He$bsays $gsir:lady;", true)]
    [TestCase("It costs 5$", false)]
    [TestCase("First$bsecond", false)]
    public void TheVariablesOfThePlayerAreKnown(string text, bool has) => Assert.That(SceneText.HasPlayerVariable(text), Is.EqualTo(has));

    [TestCase("Hello there!", "Hello  there!", true)]
    [TestCase("Well done, $n. (Go on)", "Well done, Somebody. (Go on)", true)]
    [TestCase("Well done, $n. (Go on)", "Well done!", false)]
    [TestCase("One.\n\nTwo", "One.$b$BTwo", true)]
    [TestCase("Go, $gbrother:sister; of the tribe", "Go, sister of the tribe", true)]
    [TestCase("$n", "Anything", false)]
    [TestCase("Oh no, you didn't!", "Oh no you didn't!", true)]
    [TestCase("What?", "What!", false)]
    [TestCase("...", ".", false)]
    [TestCase(null, "Anything", false)]
    [TestCase("Text", null, false)]
    public void Same(string? database, string? sniffed, bool expected)
    {
        Assert.That(SceneText.Same(database, sniffed), Is.EqualTo(expected));
        Assert.That(SceneText.IsSameLine(database, sniffed), Is.EqualTo(expected));
    }

    [TestCase("It looks like they made quite a mess down there.", "It looks like they made quite a mess from down there.", true)]
    [TestCase("It looks like they made quite a mess from down there.", "It looks like they made quite a mess down there.", true)]
    [TestCase("We will leave you alone here when you do it.", "We will not leave you alone here when you do it.", false)]
    [TestCase("I have seen two of them go to the river.", "I have seen three of them go to the river.", false)]
    [TestCase("Come here!", "Come over here!", false)]
    [TestCase("Don't ya worry, man. Just leave it to Rokhan. She be comin'.", "Don't ya worry, mon. Just leave it to Rokhan. She be comin'.", true)]
    [TestCase("Whoa! You're me! Hey, my equipment got an upgrade! Cool!", "Whoa! You're me! Hey, my equipment got an upgrade. Cool!", true)]
    [TestCase("There are 10 of them and they come to us.", "There are 20 of them and they come to us.", false)]
    [TestCase("We are not here to help all of them.", "We are now here to help all of them.", false)]
    public void ALongLineCanHaveOneWordMore(string database, string sniffed, bool expected)
    {
        Assert.That(SceneText.IsSameLine(database, sniffed), Is.EqualTo(expected));
        Assert.That(SceneText.Same(database, sniffed), Is.False, "a text of a quest is corrected");
    }
}
