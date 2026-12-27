using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Test.Extraction;

public class AmbientObservationTests
{
    private static AmbientObservation Said(params string[] lines)
    {
        var seen = new AmbientObservation();
        string? before = null;
        foreach (var line in lines)
        {
            seen.Count++;
            seen.AddLine(new SniffEvent { Type = SniffEventType.Chat, Text = line }, before);
            before = line;
        }
        return seen;
    }

    [Test]
    public void RandomLinesAreNoScene() => Assert.That(Said("a", "b", "a", "c", "c", "b", "c", "a", "a", "b").IsScene, Is.False);

    [Test]
    public void OneRepeatedLineIsNoScene() => Assert.That(Said("a", "a", "a", "a").IsScene, Is.False);

    [Test]
    public void LinesInTheSameOrderAreAScene() => Assert.That(Said("a", "b", "c", "a", "b", "c", "a", "b", "c").IsScene);

    [Test]
    public void LinesSaidOnceAreAScene() => Assert.That(Said("a", "b", "c", "d").IsScene);

    [Test]
    public void LinesWithAnswersAreAScene()
    {
        var seen = Said("a", "b", "a", "a", "b");
        seen.InTalk = 3;
        Assert.That(seen.IsScene);
        Assert.That(seen.Lines.Values.Sum(l => l.Count), Is.EqualTo(5));
    }
}
