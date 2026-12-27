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
}
