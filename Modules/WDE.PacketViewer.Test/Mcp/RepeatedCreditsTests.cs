using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Test.Mcp;

public class RepeatedCreditsTests
{
    private const uint Own = 12676, Other = 12690;

    private static readonly SniffEvent[] Window =
        [.. new (uint Quest, uint Count)[] { (Own, 1), (Other, 1), (Own, 2), (Other, 2), (Other, 3) }.Select((c, i) => Credit(i, c.Quest, c.Count))];

    [Test]
    public void OnlyTheFirstCreditOfAnotherQuestIsAStep()
    {
        var others = RepeatedCredits.Of(Window, Own);
        Assert.That(Window.Where(e => !others.IsHidden(e)).Select(e => e.Packet), Is.EqualTo(new[] { 0, 1, 2 }));
        Assert.That(others.RestOf(Window[1]), Is.EqualTo(", then 2 more until 3/9 (packet 4)"));
        Assert.That(others.RestOf(Window[0]), Is.Empty);
    }

    [Test]
    public void WithoutAQuestAllAreSteps()
    {
        var others = RepeatedCredits.Of(Window, null);
        Assert.That(Window.Any(others.IsHidden), Is.False);
    }

    [Test]
    public void ManyOfTheQuestItselfAreShortened()
    {
        SniffEvent[] window = [.. Enumerable.Range(1, 9).Select(i => Credit(i, Own, (uint)i))];
        var credits = RepeatedCredits.Of(window, Own);
        Assert.That(window.Where(e => !credits.IsHidden(e)).Select(e => e.Packet), Is.EqualTo(new[] { 1, 2, 3, 9 }));
        Assert.That(credits.RestOf(window[2]), Is.EqualTo(", then 5 more until 8/9 (packet 8)"));
    }

    private static SniffEvent Credit(int packet, uint quest, uint count) => new() { Type = SniffEventType.QuestKillCredit, Packet = packet, Quest = quest, Id = 5, Count = count, Required = 9 };
}
