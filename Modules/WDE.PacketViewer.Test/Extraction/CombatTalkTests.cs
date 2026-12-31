using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class CombatTalkTests
{
    private CombatTalk talk = new();
    private void Event(long time, string guid, SniffEventType type, string? text = null, float? health = null) =>
        talk.Add(new SniffEvent { TimeMs = time, Guid = guid, Entry = 7, Type = type, Text = text, HealthPct = health });

    private string Lines() => string.Join("; ", talk.LinesOf(7, new List<string>()).Select(l => $"{l.When} {l.Chance}% {l.HealthPct} {string.Join("|", l.Line.OtherTexts.Prepend(l.Line.Text))}"));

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

    [TestCase(1700, 1600, "Aggro 100% 0 Die!", Description = "it speaks as soon as it sees its enemy, and has to run to it")]
    [TestCase(1600, 1700, "", Description = "it spoke before")]
    [TestCase(9000, 8900, "", Description = "too long ago")]
    public void TheReactionBeginsTheFight(int seesBefore, int speaksBefore, string lines)
    {
        if (seesBefore > speaksBefore)
            Event(10000 - seesBefore, "a", SniffEventType.AiReaction);
        Event(10000 - speaksBefore, "a", SniffEventType.Chat, "Die!");
        if (seesBefore < speaksBefore)
            Event(10000 - seesBefore, "a", SniffEventType.AiReaction);
        Event(10000, "a", SniffEventType.CombatEnter);
        Event(30000, "a", SniffEventType.CombatExit);
        talk.EndOfSniff();
        Assert.That(Lines(), Is.EqualTo(lines));
    }

    [TestCase(15f, null, "Aggro 35% 0 Die!")]
    [TestCase(41f, null, "Aggro 100% 0 Die!")]
    [TestCase(41f, CreatureTextType.Yell, "Aggro 35% 0 Die!", Description = "a yell is heard there")]
    public void AFightFarAwayTellsNoChance(float yards, CreatureTextType? type, string lines)
    {
        for (int i = 0; i < 3; ++i)
        {
            talk.Add(new SniffEvent { TimeMs = i * 100000, Guid = "c" + i, Entry = 7, Type = SniffEventType.CombatEnter, YardsToPlayer = i == 0 ? 3 : yards });
            if (i == 0)
                talk.Add(new SniffEvent { TimeMs = 100, Guid = "c0", Entry = 7, Type = SniffEventType.Chat, Text = "Die!", ChatType = (int?)type });
        }
        talk.EndOfSniff();
        Assert.That(Lines(), Is.EqualTo(lines));
    }

    [TestCase("enemy", "")]
    [TestCase("somebody", "Aggro 100% 0 One less!")]
    public void ALineToSomebodyWhoJustDiedIsOfTheKill(string speaksTo, string lines)
    {
        Event(0, "a", SniffEventType.CombatEnter);
        Event(1000, "enemy", SniffEventType.Death);
        talk.Add(new SniffEvent { TimeMs = 1100, Guid = "a", Entry = 7, Type = SniffEventType.Chat, Text = "One less!", Target = speaksTo });
        talk.EndOfSniff();
        Assert.That(Lines(), Is.EqualTo(lines));
    }

    [Test]
    public void ALineOfASpawnInAFightIsOfTheAggroWhenTheOthersAreSilent()
    {
        for (int i = 0; i < 3; ++i)
            Event(i * 100000, "c" + i, SniffEventType.Spawn);
        Event(300000, "d", SniffEventType.Spawn);
        Event(300000, "d", SniffEventType.CombatEnter);
        Event(300170, "d", SniffEventType.Chat, "Traitor!");
        talk.EndOfSniff();
        Assert.That(Lines(), Is.EqualTo("Aggro 100% 0 Traitor!"));
    }

    [TestCase(1400, "")]
    [TestCase(20000, "Aggro 100% 0 Whip!")]
    public void WhoLeavesAfterItsLineDoesNotSayItToItsEnemy(int leavesAfter, string lines)
    {
        Event(0, "a", SniffEventType.CombatEnter);
        Event(600, "a", SniffEventType.Chat, "Whip!");
        Event(600 + leavesAfter, "a", SniffEventType.Despawn);
        talk.EndOfSniff();
        Assert.That(Lines(), Is.EqualTo(lines));
    }

    /// <summary>One of three fights begins some time after the spawn, and it says the same line again.</summary>
    [Test]
    public void ALineOfTheSpawnIsNotOneOfTheAggroToo()
    {
        for (int i = 0; i < 3; ++i)
        {
            var guid = "c" + i;
            var start = i * 100000;
            Event(start, guid, SniffEventType.Spawn);
            if (i > 0)
                Event(start + 100, guid, SniffEventType.Chat, "Die!");
            Event(start + 20000, guid, SniffEventType.CombatEnter);
            if (i == 0)
                Event(start + 20100, guid, SniffEventType.Chat, "Die!");
        }
        talk.EndOfSniff();
        Assert.That(Lines(), Is.EqualTo("Spawn 65% 0 Die!"));
    }

    [Test]
    public void WhoIsKilledAtOnceSaysItsLastWordsAsTheSecondLine()
    {
        Event(0, "a", SniffEventType.AiReaction);
        Event(0, "a", SniffEventType.Death);
        Event(140, "a", SniffEventType.Chat, "Die!", 0);
        Event(140, "a", SniffEventType.Chat, "I've dug my own grave...", 0);
        talk.EndOfSniff();
        Assert.That(Lines(), Is.EqualTo("Aggro 100% 0 Die!; Death 100% 0 I've dug my own grave..."));
    }

    [TestCase(18000, 110, Description = "the end of the fight comes before the death of the same moment")]
    [TestCase(1200, 120, Description = "who sees its enemy speaks at once, and not after more than a second")]
    public void ALineAfterTheDeathIsOfTheDeath(int diesAt, int later)
    {
        Event(0, "a", SniffEventType.CombatEnter);
        Event(diesAt, "a", SniffEventType.CombatExit);
        Event(diesAt, "a", SniffEventType.Death);
        Event(diesAt + later, "a", SniffEventType.Chat, "Argh");
        talk.EndOfSniff();
        Assert.That(Lines(), Is.EqualTo("Death 100% 0 Argh"));
    }

    [Test]
    public void ALineAfterALongFightWhichBeganWithTheSpawnIsOfTheDeath()
    {
        Event(0, "a", SniffEventType.AiReaction);
        Event(0, "a", SniffEventType.Spawn);
        Event(0, "a", SniffEventType.CombatEnter);
        Event(18000, "a", SniffEventType.CombatExit);
        Event(18000, "a", SniffEventType.Death);
        Event(18110, "a", SniffEventType.Chat, "Argh");
        talk.EndOfSniff();
        Assert.That(Lines(), Is.EqualTo("Death 100% 0 Argh"));
    }

    [TestCase(200)]
    [TestCase(-100, Description = "the packet of the line can come first")]
    public void ALineOfOneWhichAppearsFightingIsOfTheSpawn(int lineAt)
    {
        const string line = "We will battle together!";
        if (lineAt < 0)
            Event(lineAt, "a", SniffEventType.Chat, line);
        Event(0, "a", SniffEventType.Spawn);
        Event(0, "a", SniffEventType.CombatEnter);
        if (lineAt > 0)
            Event(lineAt, "a", SniffEventType.Chat, line);
        talk.EndOfSniff();
        Assert.That(Lines(), Is.EqualTo("Spawn 100% 0 " + line));
        Assert.That(talk.SaidAt(7), Is.EquivalentTo(new SaidLine[] { new(CombatCast.Spawn, line), new(CombatCast.Spawn, line), new(CombatCast.Aggro, line) }), "an event of the aggro does the same");
    }

    [TestCase(false, "Aggro 35% 0 Pig!", Description = "more creatures speak when they see an enemy")]
    [TestCase(true, "Aggro 65% 0 Die!|Pig!", Description = "who lives longer tells when they speak")]
    public void ALineOfOneKilledAtOnce(bool hasLongFight, string lines)
    {
        Event(0, "a", SniffEventType.AiReaction);
        Event(0, "a", SniffEventType.Death);
        Event(120, "a", SniffEventType.Chat, "Pig!");
        foreach (var (guid, start) in new[] { ("b", 50000), ("c", 90000) })
        {
            Event(start, guid, SniffEventType.CombatEnter);
            if (hasLongFight && guid == "b")
                Event(start + 180, guid, SniffEventType.Chat, "Die!");
            Event(start + 20000, guid, SniffEventType.Death);
        }
        talk.EndOfSniff();
        Assert.That(Lines(), Is.EqualTo(lines));
    }

    [TestCase(0f, "Death 100% 0 %s explodes!")]
    [TestCase(100f, "Aggro 100% 0 %s explodes!", Description = "it still has all its health")]
    public void WhatIsToldOfADeadOneIsOfTheDeath(float health, string lines)
    {
        Event(0, "a", SniffEventType.AiReaction);
        Event(0, "a", SniffEventType.Death);
        Event(110, "a", SniffEventType.Chat, "%s explodes!", health);
        talk.EndOfSniff();
        Assert.That(Lines(), Is.EqualTo(lines));
    }

    [TestCase(SniffEventType.GossipSelect, 1000, "")]
    [TestCase(SniffEventType.GossipSelect, 3600, "Aggro 100% 0 Good luck")]
    [TestCase(SniffEventType.PlayerSpellClick, 3600, "")]
    [TestCase(SniffEventType.PlayerSpellClick, 10000, "Aggro 100% 0 Good luck")]
    public void AnAnswerIsNoLineOfTheFight(SniffEventType question, long after, string lines)
    {
        Event(0, "a", question);
        Event(after, "a", SniffEventType.Chat, "Good luck");
        Event(after + 200, "a", SniffEventType.CombatEnter);
        talk.EndOfSniff();
        Assert.That(Lines(), Is.EqualTo(lines));
    }

    [TestCase(false, true, "", Description = "the other fight without the rod is silent")]
    [TestCase(true, false, "", Description = "it speaks without a fight, too")]
    [TestCase(false, false, "Aggro 100% 0 Enough!", Description = "nothing tells which of the two it is")]
    public void AnItemMakesItSpeak(bool alsoWithoutFight, bool hasOtherFight, string lines)
    {
        const uint Rod = 56033;
        talk.AddItem(new SniffEvent { Type = SniffEventType.PlayerUseItem, Spell = Rod });
        UseRodOn("a", 1000);
        Event(1010, "a", SniffEventType.CombatEnter);
        Event(1200, "a", SniffEventType.Chat, "Enough!");
        if (alsoWithoutFight)
        {
            UseRodOn("b", 50000);
            Event(50200, "b", SniffEventType.Chat, "Back to work...");
        }
        if (hasOtherFight)
            Event(90000, "c", SniffEventType.CombatEnter);
        talk.EndOfSniff();
        Assert.That(Lines(), Is.EqualTo(lines));

        void UseRodOn(string guid, long time) =>
            talk.AddItem(new SniffEvent { TimeMs = time, Type = SniffEventType.SpellCast, ObjectType = UniversalHighGuid.Player, Guid = "player", Spell = Rod, Target = guid });
    }

    [TestCase(4, "Spawn 100% 0 Run!")]
    [TestCase(1, "", Description = "the others are silent, so something else makes it speak")]
    public void ThePauseBeforeTheLineOfTheSpawn(int speaking, string lines)
    {
        for (int i = 0; i < 4; ++i)
        {
            Event(i * 100000 + 1, "c" + i, SniffEventType.Spawn);
            if (i < speaking)
                Event(i * 100000 + 2500, "c" + i, SniffEventType.Chat, "Run!");
        }
        talk.EndOfSniff();
        Assert.That(Lines(), Is.EqualTo(lines));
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
        Assert.That(talk.SaidAt(7), Is.EquivalentTo(new SaidLine[] { new(CombatCast.Aggro, "Die!"), new(CombatCast.Spawn, "Die!") }));
    }

    [Test]
    public void ALineAfterTheSpawnIsOfItWhenOtherFightsHaveNone()
    {
        Event(0, "a", SniffEventType.Spawn);
        Event(1300, "a", SniffEventType.Chat, "Me help!");
        Event(6000, "a", SniffEventType.CombatEnter);
        Event(100000, "b", SniffEventType.Spawn);
        Event(100400, "b", SniffEventType.CombatEnter);
        Event(101300, "b", SniffEventType.Chat, "Me help!");
        talk.EndOfSniff();
        Assert.That(Lines(), Is.EqualTo("Spawn 100% 0 Me help!"));
    }

    [TestCase(110, "Aggro 100% 0 Die!; Death 100% 0 Argh")]
    [TestCase(20, "Aggro 100% 0 Die!; Death 100% 0 Argh")]
    public void KilledByOneHit(int second, string lines)
    {
        Event(0, "a", SniffEventType.Chat, "Die!");
        Event(10, "a", SniffEventType.Death);
        Event(second, "a", SniffEventType.Chat, "Argh");
        talk.EndOfSniff();
        Assert.That(Lines(), Is.EqualTo(lines));
    }

    /// <summary>Without a combat flag the creature is known to fight since it saw its enemy.</summary>
    [TestCase(18000, "Death 100% 0 Argh")]
    [TestCase(200, "Aggro 100% 0 Argh", Description = "nothing tells it")]
    public void ALineAfterTheDeathIsNotTheOneOfTheAggro(long fightMs, string lines)
    {
        Event(0, "a", SniffEventType.AiReaction);
        Event(fightMs, "a", SniffEventType.Death);
        Event(fightMs + 110, "a", SniffEventType.Chat, "Argh");
        talk.EndOfSniff();
        Assert.That(Lines(), Is.EqualTo(lines));
    }

    [TestCase("Argh", "Death 100% 0 Argh")]
    [TestCase("Die!", "Aggro 100% 0 Die!")]
    [TestCase("Hm", "Aggro 100% 0 Hm")]
    public void OtherCreaturesTellWhichLineItIs(string line, string lines)
    {
        void Other(long time, SniffEventType type, string? text = null) => talk.Add(new SniffEvent { TimeMs = time, Guid = "other", Entry = 8, Type = type, Text = text });
        Event(0, "a", SniffEventType.AiReaction);
        Event(0, "a", SniffEventType.Death);
        Event(110, "a", SniffEventType.Chat, line);
        Other(5000, SniffEventType.CombatEnter);
        Other(5100, SniffEventType.Chat, "Die!");
        Other(15000, SniffEventType.Death);
        Other(15100, SniffEventType.Chat, "Argh");
        talk.EndOfSniff();
        Assert.That(Lines(), Is.EqualTo(lines));
    }

    [Test]
    public void OtherFightsTellWhichLineItIs()
    {
        Event(0, "a", SniffEventType.CombatEnter);
        Event(100, "a", SniffEventType.Chat, "Die!");
        Event(9000, "a", SniffEventType.Death);
        // killed at once
        Event(20000, "b", SniffEventType.CombatEnter);
        Event(20010, "b", SniffEventType.Death);
        Event(20100, "b", SniffEventType.Chat, "Die!");
        talk.EndOfSniff();
        Assert.That(Lines(), Is.EqualTo("Aggro 100% 0 Die!"));
    }

    [Test]
    public void TheLineCanComeBeforeTheSpawn()
    {
        Event(0, "a", SniffEventType.Chat, "Die!");
        Event(30, "a", SniffEventType.AiReaction);
        Event(30, "a", SniffEventType.Spawn);
        talk.EndOfSniff();
        Assert.That(Lines(), Is.EqualTo("Spawn 100% 0 Die!"));
    }

    [Test]
    public void RunsForHelp()
    {
        Event(0, "a", SniffEventType.CombatEnter);
        Event(9000, "a", SniffEventType.Chat, "%s attempts to run away in fear!", 17.5f);
        Assert.That(Lines(), Is.EqualTo("LowHealth 100% 20 "));
    }
}
