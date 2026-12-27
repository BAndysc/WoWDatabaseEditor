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
    }
}
