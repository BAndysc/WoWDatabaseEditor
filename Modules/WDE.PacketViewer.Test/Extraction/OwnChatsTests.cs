using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class OwnChatsTests
{
    private const uint Sassy = 1, Hobart = 2, Greely = 3;
    private const string Player = "player";
    private static readonly HashSet<string> Creatures = ["1", "2", "3"];

    private static SniffEvent Line(int second, uint entry, string text, string? target = null) => new()
    {
        Packet = second, TimeMs = second * 1000, Type = SniffEventType.Chat, Guid = $"{entry}", Entry = entry, Text = text, Target = target, ObjectType = UniversalHighGuid.Creature
    };

    /// <summary>One says something, the other one answers.</summary>
    private static IEnumerable<SniffEvent> Chat(int second, int number) => [Line(second, Hobart, $"The sky is falling {number}!"), Line(second + 3, Greely, $"It's not {number}", $"{Hobart}")];

    [TestCase(5, 2, Description = "they chat all day")]
    [TestCase(1, 1, Description = "nobody knows")]
    public void WhoChatsAllDayIsInNoSceneOfOthers(int chats, int talks)
    {
        List<SniffEvent> talk = [Line(1000, Sassy, "Upstairs, boss!", Player), .. Chat(1002, 9)];
        List<SniffEvent> events = [.. Enumerable.Range(0, chats).SelectMany(i => Chat(100 + i * 100, i % 2)), .. talk];
        var split = new OwnChats(events).Split(talk, Creatures.Contains).ToList();
        Assert.That(split, Has.Count.EqualTo(talks));
        Assert.That(split[0].Select(l => l.Entry).Distinct().Count(), Is.EqualTo(talks == 1 ? 3 : 1));
    }

    [Test]
    public void ATalkWhichIsPlayedOftenStaysTogether()
    {
        var plays = Enumerable.Range(0, 5).Select(i => new List<SniffEvent> { Line(100 + i * 100, Sassy, "Upstairs!"), Line(103 + i * 100, Hobart, $"I come {i % 2}!") }).ToList();
        Assert.That(new OwnChats([.. plays.SelectMany(p => p)]).Split(plays[0], Creatures.Contains).ToList(), Has.Count.EqualTo(1));
    }

    [Test]
    public void WhoSpeaksToThemIsInTheirTalk()
    {
        List<SniffEvent> talk = [Line(1000, Sassy, "Be quiet!", $"{Hobart}"), .. Chat(1002, 9)];
        List<SniffEvent> events = [.. Enumerable.Range(0, 5).SelectMany(i => Chat(100 + i * 100, i % 2)), .. talk];
        Assert.That(new OwnChats(events).Split(talk, Creatures.Contains).ToList(), Has.Count.EqualTo(1));
    }
}
