using System.Linq;
using NUnit.Framework;
using WDE.MapRenderer.Managers.Entities;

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
            Assert.That(line.Length, Is.InRange(1, 54));
    }

    [Test]
    public void LongWordIsNotBroken()
    {
        var word = new string('a', 80);
        Assert.AreEqual(word, UnitTextSystem.SplitLongText(word));
        Assert.AreEqual(word + "\nb", UnitTextSystem.SplitLongText(word + " b"));
    }
}
