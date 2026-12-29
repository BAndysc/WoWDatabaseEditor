using NUnit.Framework;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction.Drafts;

namespace WDE.PacketViewer.Test.Extraction;

public class SceneBroadcastTextsTests
{
    private const string Line = "By the Light!";

    private static IBroadcastText Text(uint id, string? male = Line) => new AbstractBroadcastText { Id = id, Text = male, Text1 = Line };

    [Test]
    public void TheIdsOfOtherLinesAreNear()
    {
        Assert.That(SceneBroadcastTexts.Choose([Text(20469), Text(26396)], [[26392, 100]]).Id, Is.EqualTo(26396));
        Assert.That(SceneBroadcastTexts.Choose([Text(20469), Text(26396)], []).Id, Is.EqualTo(20469));
        Assert.That(SceneBroadcastTexts.Choose([Text(20469), Text(26396)], [[], [20000]]).Id, Is.EqualTo(20469));
    }

    [Test]
    public void ATextForOneGenderIsTheLastChoice()
    {
        Assert.That(SceneBroadcastTexts.Choose([Text(20469, ""), Text(26396)], [[20470]]).Id, Is.EqualTo(26396));
        Assert.That(SceneBroadcastTexts.Choose([Text(20469, "")], []).Id, Is.EqualTo(20469));
    }
}
