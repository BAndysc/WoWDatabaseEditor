using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Test.Extraction;

public class CreatureTextExtractorTests
{
    private const uint Roar = 53, Talk = 1, Voice = 7274;

    private static SniffEvent Line(string text, uint? emote = null, uint? sound = null) => new() { Type = SniffEventType.Chat, Text = text, Emote = (int?)emote, Sound = sound };
    private static AbstractCreatureText Known(byte group, string text, uint emote = 0) => new() { GroupId = group, Text = text, Emote = emote };

    private static CreatureTextExtractor.Difference[] Compare(IReadOnlyList<ICreatureText> known, IEnumerable<uint> ofScript, params SniffEvent[] lines) =>
        [.. CreatureTextExtractor.Compare(lines, known, ofScript.ToHashSet(), _ => false)];

    [Test]
    public void ALineGetsItsEmoteAndItsVoice()
    {
        var found = Compare([Known(0, "Hello."), Known(1, "Show yourself!")], [], Line("Show yourself!", Roar, Voice), Line("Hello.")).Single();
        Assert.That((found.Line.GroupId, found.Emote, found.Sound), Is.EqualTo(((byte)1, (uint?)Roar, (uint?)Voice)));
    }

    [Test]
    public void AnEmoteWhichIsNotAlwaysThereIsOfSomethingElse() => Assert.That(Compare([Known(0, "Hello.")], [], Line("Hello.", Roar), Line("Hello.")), Is.Empty);

    [Test]
    public void AnEmoteOfTheScriptWouldBePlayedTwice() => Assert.That(Compare([Known(0, "Hello.")], [Roar], Line("Hello.", Roar)), Is.Empty);

    [Test]
    public void ALineWithoutAnEmoteInTheSniffKeepsTheOneOfTheDatabase() => Assert.That(Compare([Known(0, "Hello.", Talk)], [], Line("Hello.")), Is.Empty);
}
