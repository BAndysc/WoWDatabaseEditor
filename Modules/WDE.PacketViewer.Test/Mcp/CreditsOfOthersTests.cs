using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Test.Mcp;

public class CreditsOfOthersTests
{
    private const uint Own = 12676, Other = 12690;

    private static readonly SniffEvent[] Window =
        [.. new (uint Quest, uint Count)[] { (Own, 1), (Other, 1), (Own, 2), (Other, 2), (Other, 3) }.Select((c, i) => new SniffEvent { Type = SniffEventType.QuestKillCredit, Packet = i, Quest = c.Quest, Id = 5, Count = c.Count, Required = 9 })];

    [Test]
    public void OnlyTheFirstCreditOfAnotherQuestIsAStep()
    {
        var others = CreditsOfOthers.Of(Window, Own);
        Assert.That(Window.Where(e => !others.IsRepeated(e)).Select(e => e.Packet), Is.EqualTo(new[] { 0, 1, 2 }));
        Assert.That(others.RestOf(Window[1]), Is.EqualTo(", then 2 more until 3/9 (packet 4)"));
        Assert.That(others.RestOf(Window[0]), Is.Empty);
    }

    [Test]
    public void WithoutAQuestAllAreSteps()
    {
        var others = CreditsOfOthers.Of(Window, null);
        Assert.That(Window.Any(others.IsRepeated), Is.False);
    }
}
