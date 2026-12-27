using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Extraction.Drafts.Models;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Test.Extraction;

public class DraftedTextsTests
{
    private const uint Entry = 7;
    private const int Say = 12, Yell = 14, Bow = 2;

    private static SniffEvent Line(int type, int? emote = null) => new() { Type = SniffEventType.Chat, Entry = Entry, Text = "Hello there!", ChatType = type, Emote = emote, Packet = 5 };

    [TestCase(Say, 0u, 0u, 100, null)]
    [TestCase(Say, 2u, 0u, 100, null)]
    [TestCase(Yell, 0u, 0u, 100, "Yell")]
    [TestCase(Say, 5u, 0u, 100, "emote")]
    [TestCase(Say, 0u, 9u, 100, "sound")]
    [TestCase(Say, 0u, 0u, 0, "probability")]
    public void HowALineIsSaidIsCompared(int type, uint emote, uint sound, int probability, string? problem)
    {
        var row = new CreatureTextRow { Entry = Entry, Group = 1, Id = 0, Text = "Hello there!", Type = type, Language = 0, Emote = emote, Sound = sound, BroadcastTextId = 0, Probability = probability };
        // (it bows only sometimes)
        var problems = DraftedTexts.Check(ScriptDrafts.Of([SniffScriptDraft.Insert(CreatureTextRow.Table, new[] { row })]), [Line(Say), Line(Say, Bow)]).Select(p => p.Message).ToList();
        Assert.That(problems, problem == null ? Is.Empty : Has.One.Contains(problem));
    }

    [TestCase(50, 50, 1)]
    [TestCase(50, null, 0, Description = "once without a voice: it can be of something else")]
    public void AVoiceWhichTheRowLacksIsTold(int? first, int? second, int problems)
    {
        var row = new CreatureTextRow { Entry = Entry, Group = 1, Id = 0, Text = "Hello there!", Type = Say, Language = 0, Emote = 0, Sound = 0, BroadcastTextId = 0, Probability = 100 };
        SniffEvent[] lines = [Line(Say), Line(Say)];
        (lines[0].Sound, lines[1].Sound) = ((uint?)first, (uint?)second);
        Assert.That(DraftedTexts.Check(ScriptDrafts.Of([SniffScriptDraft.Insert(CreatureTextRow.Table, new[] { row })]), lines).ToList(), Has.Count.EqualTo(problems));
    }
}
