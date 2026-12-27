using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Test.Extraction;

public class CombatTalkTests
{
    private CombatTalk talk = new();
    private void Event(long time, string guid, SniffEventType type, string? text = null, float? health = null) =>
        talk.Add(new SniffEvent { TimeMs = time, Guid = guid, Entry = 7, Type = type, Text = text, HealthPct = health });

    private string Lines() => string.Join("; ", talk.LinesOf(7, new List<string>()).Select(l => $"{l.When} {l.Chance}% {l.HealthPct} {string.Join("|", (l.Line.OtherTexts ?? new()).Prepend(l.Line.Text))}"));

    [SetUp]
    public void Clear() => talk = new CombatTalk();

    [Test]
    public void LinesAtTheBeginningAndAtTheEnd()
    {
        for (int i = 0; i < 4; ++i)
        {
            var guid = "c" + i;
            var start = i * 100000;
            if (i == 0)
                Event(start - 100, guid, SniffEventType.Chat, "Die!"); // the line comes first
            Event(start, guid, SniffEventType.CombatEnter);
            if (i is 1 or 2)
                Event(start + 200, guid, SniffEventType.Chat, i == 1 ? "Die!" : "For Loken!");
            Event(start + 8000, guid, SniffEventType.Chat, "In the middle");
            if (i == 3)
                Event(start + 9900, guid, SniffEventType.Chat, "Argh");
            Event(start + 10000, guid, SniffEventType.Death);
        }
        talk.EndOfSniff();
        Assert.That(Lines(), Is.EqualTo("Aggro 75% 0 Die!|For Loken!; Death 25% 0 Argh"));
    }

    [Test]
    public void WhatItSaysAllTheTimeIsNoLineOfAFight()
    {
        Event(0, "a", SniffEventType.Chat, "Dig");
        Event(10000, "a", SniffEventType.Chat, "Dig");
        Event(20000, "a", SniffEventType.CombatEnter);
        Event(20100, "a", SniffEventType.Chat, "Dig");
        talk.EndOfSniff();
        Assert.That(Lines(), Is.Empty);
    }

    [Test]
    public void ALineOfAFightRightAfterTheSpawnIsOneOfBoth()
    {
        Event(0, "a", SniffEventType.Spawn);
        Event(10, "a", SniffEventType.CombatEnter);
        Event(150, "a", SniffEventType.Chat, "Die!");
        talk.EndOfSniff();
        Assert.That(talk.SaidAt(7), Is.EquivalentTo(new[] { (CombatCast.Aggro, "Die!"), (CombatCast.Spawn, "Die!") }));
    }

    [Test]
    public void KilledByOneHit()
    {
        Event(0, "a", SniffEventType.Chat, "Die!");
        Event(10, "a", SniffEventType.Death);
        Event(20, "a", SniffEventType.Chat, "Argh");
        talk.EndOfSniff();
        Assert.That(Lines(), Is.EqualTo("Aggro 100% 0 Die!; Death 100% 0 Argh"));
    }

    [Test]
    public void RunsForHelp()
    {
        Event(0, "a", SniffEventType.CombatEnter);
        Event(9000, "a", SniffEventType.Chat, "%s attempts to run away in fear!", 17.5f);
        Assert.That(Lines(), Is.EqualTo("LowHealth 100% 20 "));
    }
}
