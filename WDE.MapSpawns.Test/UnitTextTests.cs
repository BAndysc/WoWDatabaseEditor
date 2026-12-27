using TheEngine.Components;
using System.Linq;
using NUnit.Framework;
using WDE.MapRenderer.Managers.Entities;
using WDE.MpqReader.DBC;

namespace WDE.MapSpawns.Test;

public class UnitTextTests
{
    [Test]
    public void ShortTextStaysAsItIs()
    {
        Assert.AreEqual("Hello there", UnitTextSystem.SplitLongText("Hello there"));
    }

    [Test]
    public void LongTextBreaksAtSpacesAndLosesNothing()
    {
        var text = string.Join(' ', Enumerable.Range(100, 60));
        var result = UnitTextSystem.SplitLongText(text);
        Assert.AreEqual(text, result.Replace('\n', ' '));
        foreach (var line in result.Split('\n'))
            Assert.That(line.Length, Is.InRange(1, 42));
    }

    [Test]
    public void LinesHaveSimilarLengths()
    {
        var lines = UnitTextSystem.SplitLongText("You have our full cooperation, lieutenant. Thanks.").Split('\n');
        Assert.AreEqual(2, lines.Length);
        Assert.That(lines[1].Length, Is.GreaterThan(15));
    }

    [Test]
    public void LongWordIsNotBroken()
    {
        var word = new string('a', 80);
        Assert.AreEqual(word, UnitTextSystem.SplitLongText(word));
        Assert.AreEqual(word + "\nb", UnitTextSystem.SplitLongText(word + " b"));
    }

    [Test]
    public void NameColors()
    {
        var friendly = UnitTextSystem.GetNameColor(0, FactionGroups.Alliance, FactionGroups.Horde);
        var hostile = UnitTextSystem.GetNameColor(FactionGroups.Monster, 0, FactionGroups.Player);
        var neutral = UnitTextSystem.GetNameColor(0, 0, 0);
        Assert.AreEqual(friendly, UnitTextSystem.GetNameColor(FactionGroups.Horde, 0, FactionGroups.Alliance));
        Assert.Greater(friendly.Y, friendly.X);
        Assert.Greater(hostile.X, hostile.Y);
        Assert.AreNotEqual(neutral, friendly);
        Assert.AreNotEqual(neutral, hostile);
    }

    [Test]
    public void NameOfAnEntityIsCutBetweenLetters()
    {
        Assert.AreEqual(new string('a', EntityName.MaxLength), EntityName.FromString(new string('a', 50)).DebugToString());
        // 3 bytes each
        Assert.AreEqual(new string('獸', EntityName.MaxLength / 3), EntityName.FromString(new string('獸', 50)).DebugToString());
        // 2 bytes each, after a letter of one: the last byte stays free
        Assert.AreEqual("a" + new string('ж', 14), EntityName.FromString("a" + new string('ж', 50)).DebugToString());
        Assert.AreEqual("", EntityName.FromString(null!).DebugToString());
    }
}
