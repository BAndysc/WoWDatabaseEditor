using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class RandomOrderTests
{
    private const uint Brewer = 7, Helper = 8, Barrel = 9, Toss = 500;

    /// <param name="plays">a letter per line, a space is a long pause</param>
    /// <param name="answered">the line with which the helper comes and which the player answers</param>
    private static List<SniffEvent> Events(string plays, char answered = '-')
    {
        var events = new List<SniffEvent>();
        var time = 0;
        foreach (var line in plays)
        {
            time += line == ' ' ? 60000 : 5000;
            if (line == ' ')
                continue;
            Add(SniffEventType.Chat, Brewer, 0).Text = line.ToString();
            if (line != answered)
                continue;
            Add(SniffEventType.Spawn, Helper, 100);
            Add(SniffEventType.PlayerUseGameobject, Barrel, 2000).ObjectType = UniversalHighGuid.GameObject;
            var cast = Add(SniffEventType.SpellCast, 0, 2100);
            (cast.ObjectType, cast.Spell) = (UniversalHighGuid.Player, Toss);
        }
        return events;

        SniffEvent Add(SniffEventType type, uint entry, int after)
        {
            var e = new SniffEvent { Packet = events.Count + 1, TimeMs = time + after, Type = type, Guid = $"guid{entry}", Entry = entry, ObjectType = UniversalHighGuid.Creature };
            events.Add(e);
            return e;
        }
    }

    [TestCase("abcd abcd abcd", Description = "the same play again")]
    [TestCase("abcd acd bcd", Description = "a line was not heard")]
    [TestCase("abcabcabc", Description = "it starts again without a pause")]
    [TestCase("abac abac", Description = "a line which is said twice")]
    [TestCase("ab ba", Description = "only two")]
    public void AnOrdinaryTalkIsNotRandom(string plays) => Assert.That(RandomOrder.Find(Events(plays), Brewer), Is.Null);

    [Test]
    public void TheOnesAtTheSamePlaceAreAChoice()
    {
        // it asks for a, b or c, thanks with x or y and ends with e
        var order = RandomOrder.Find(Events("sbxaycxbye saxcybxaye sc sbyaxbxcye", 'b'), Brewer)!;
        Assert.That(order.Choices.Select(c => string.Concat(c.Lines.Select(l => l.Text).Order())), Is.EqualTo(new[] { "abc", "xy" }));
        Assert.That((order.Plays, order.Rounds), Is.EqualTo((4, new LineRange(1, 4))));
        Assert.That(order.Beginnings, Is.EqualTo(new[] { "s" }));
        Assert.That(order.Endings, Is.EqualTo(new[] { "e" }));
        Assert.That(order.Choices[0].Lines.Single(l => l.Text == "b"), Is.EqualTo(new RandomLine("b", 5, Helper, Barrel, Toss)));
        Assert.That(order.Choices[0].Lines.Single(l => l.Text == "a"), Is.EqualTo(new RandomLine("a", 4, null, null, null)));
        Assert.That(order.IsIn(["a", "b"]), Is.True);
        Assert.That(order.IsIn(["s", "a", "e"]), Is.True, "it ended in the first round");
        Assert.That(order.IsIn(["other", "a"]), Is.False);
    }
}
