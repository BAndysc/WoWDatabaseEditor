using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Test.Extraction;

public class MissingLinesTests
{
    private const string Heard = "Okay, okay! I got the message!", Translated = "Okay, okay! I understand the message!", Rum = "Got some rum?", Gold = "It be gold we're after!";

    private static readonly Dictionary<string, uint> BroadcastTexts = new() { [Heard] = 5, [Rum] = 6, ["Mental note, don't mix the blue one with the green one."] = 7, ["Mental note, don't touch the blue one."] = 8 };

    private static SniffEvent Line(string text, int second = 0, string guid = "a", CreatureTextType type = CreatureTextType.Say) =>
        new() { Type = SniffEventType.Chat, Text = text, Guid = guid, TimeMs = second * 1000, ChatType = (int)type };

    private static AbstractCreatureText Known(byte group, byte id, string text, uint broadcastText = 0) => new() { GroupId = group, Id = id, Text = text, Type = CreatureTextType.Say, BroadcastTextId = broadcastText };

    private static MissingLines Find(IReadOnlyList<ICreatureText> known, params SniffEvent[] lines) => MissingLines.Find(lines, known, text => BroadcastTexts.GetValueOrDefault(text));

    [Test]
    public void ATranslatedLineGetsTheRightWords()
    {
        var found = Find([Known(2, 0, Translated), Known(3, 0, "OUCH!")], Line(Heard));
        Assert.That(found.Wrong.Single().Wrong.GroupId, Is.EqualTo(2));
        Assert.That(found.Count, Is.EqualTo(1));
    }

    [Test]
    public void AnotherRealLineWithNearlyTheSameWordsStays()
    {
        var found = Find([Known(0, 0, "Mental note, don't touch the blue one.")], Line("Mental note, don't mix the blue one with the green one."));
        Assert.That((found.Wrong.Count, found.Others.Count), Is.EqualTo((0, 1)));
    }

    [Test]
    public void AWrongTextWithTheRightIdIsSaidRight() => Assert.That(Find([Known(0, 0, "Something else", 5)], Line(Heard)).Count, Is.Zero);

    [TestCase(0, "a", CreatureTextType.Say, 1, Description = "a creature says one of them now and then")]
    [TestCase(1, "a", CreatureTextType.Say, 0, Description = "with two groups nobody knows which one it is")]
    [TestCase(0, "b", CreatureTextType.Say, 0, Description = "it says more right after it: a talk")]
    [TestCase(0, "a", CreatureTextType.Yell, 0, Description = "the others are not yelled")]
    public void ANewLineGetsIntoARandomGroup(int secondGroup, string next, CreatureTextType type, int variants)
    {
        var found = Find([Known(0, 0, "Yarr!"), Known((byte)secondGroup, 1, "Where be the booty?")], Line(Rum, 100, "b", type), Line("Yarr!", 105, next));
        Assert.That(found.Variants, Has.Count.EqualTo(variants));
        Assert.That(found.Others, Has.Count.EqualTo(1 - variants));
    }

    [Test]
    public void ALineIsToldOnce() => Assert.That(Find([Known(0, 0, "Yarr!")], Line(Gold), Line(Gold, 100), Line("Yarr!", 200)).Others.Single().Times, Is.EqualTo(2));
}
