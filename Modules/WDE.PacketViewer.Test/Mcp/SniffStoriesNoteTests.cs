using NUnit.Framework;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Test.Mcp;

public class SniffStoriesNoteTests
{
    [TestCase(false, true, false, "The database has no quest 7")]
    [TestCase(false, false, false, "The database has no quest 7")]
    [TestCase(true, false, false, "Nothing of the quest 7 is new")]
    [TestCase(true, false, true, "The sniff has nothing of the quest 7")]
    public void TellsWhyThereIsNothing(bool isInDatabase, bool hasStory, bool includesExisting, string begins) =>
        Assert.That(SniffStoriesTool.NoteOf(7, isInDatabase, hasStory, includesExisting), Does.StartWith(begins));

    [Test]
    public void AStoryNeedsNoNote() => Assert.That(SniffStoriesTool.NoteOf(7, true, true, false), Is.Null);
}
