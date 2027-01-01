using System.Collections.Generic;
using System.Linq;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class SceneFightsTests
{
    private const uint Actor = 7, Quest = 5;
    private const string Guid = "a";

    private static SniffEvent Of(SniffEventType type, long timeMs) => new() { Type = type, Packet = (int)timeMs, TimeMs = timeMs, Guid = Guid, Entry = Actor, ObjectType = UniversalHighGuid.Creature };

    private static SceneStep Step(SceneStepKind kind, long time) => new() { Kind = kind, Entry = Actor, Actor = Guid, Time = time };

    [TestCase(1000, null, false, Description = "before the fight")]
    [TestCase(4800, null, true, Description = "it opens the fight")]
    [TestCase(8000, null, true)]
    [TestCase(8000, 7000L, false, Description = "it belongs to the line")]
    [TestCase(12000, null, false, Description = "after the fight")]
    public void ACastInAFightIsOfTheScriptOfTheFights(long cast, long? line, bool isOfFight)
    {
        List<SceneStep> steps = [Step(SceneStepKind.Cast, cast)];
        if (line is { } said)
            steps.Add(Step(SceneStepKind.Talk, said));
        SceneFights.MarkCasts(steps, [Of(SniffEventType.CombatEnter, 5000), Of(SniffEventType.CombatExit, 10000)], 0, Substitute.For<IDbcSpellService>());
        Assert.That(steps[0].IsOfFight, Is.EqualTo(isOfFight));
    }

    [TestCase(SpellEffectType.Summon, 4990, false, Description = "it brings the enemies")]
    [TestCase(SpellEffectType.Summon, 8000, true, Description = "a boss which gets help")]
    [TestCase(SpellEffectType.SchoolDamage, 4990, true, Description = "it opens the fight")]
    public void WhatBringsTheEnemiesIsOfTheScene(SpellEffectType effect, int packet, bool isOfFight)
    {
        const uint spell = 66854, attacker = 43652;
        var spells = Substitute.For<IDbcSpellService>();
        spells.Exists(spell).Returns(true);
        spells.GetSpellEffectsCount(spell).Returns(1);
        spells.GetSpellEffectType(spell, 0).Returns(effect);
        spells.GetSpellEffectMiscValueA(spell, 0).Returns(attacker);
        List<SceneStep> steps = [new() { Kind = SceneStepKind.Cast, Entry = Actor, Actor = Guid, Time = packet, Packet = packet, Id = spell }];
        SceneFights.MarkCasts(steps, [Of(SniffEventType.CombatEnter, 5000), Of(SniffEventType.CombatExit, 10000)], 0, spells);
        Assert.That(steps[0].IsOfFight, Is.EqualTo(isOfFight));
    }

    [TestCase(8000, false)]
    [TestCase(6000, true)]
    public void WhoGivesUpHealsItself(long healsAt, bool isOfFight)
    {
        const uint heal = 163492;
        var spells = Substitute.For<IDbcSpellService>();
        spells.Exists(heal).Returns(true);
        spells.GetSpellEffectsCount(heal).Returns(1);
        spells.GetSpellEffectType(heal, 0).Returns(SpellEffectType.Heal);
        List<SceneStep> steps = [new() { Kind = SceneStepKind.Cast, Entry = Actor, Actor = Guid, Time = healsAt, Packet = (int)healsAt, Id = heal }, Step(SceneStepKind.Faction, 8000)];
        SceneFights.MarkCasts(steps, [Of(SniffEventType.CombatEnter, 5000), Of(SniffEventType.CombatExit, 10000)], 0, spells);
        Assert.That(steps[0].IsOfFight, Is.EqualTo(isOfFight));
    }

    [TestCase(null, 1)]
    [TestCase(Quest, 0)]
    [TestCase(Quest + 1, 1, Description = "of another quest")]
    public void AQuestWhichIsCompleteWithoutACreditIsTold(uint? credit, int notes)
    {
        List<SniffEvent> events = [new() { Type = SniffEventType.QuestObjectivesComplete, Packet = 200, TimeMs = 200, Quest = Quest }];
        if (credit is { } quest)
            events.Insert(0, new SniffEvent { Type = SniffEventType.QuestKillCredit, Packet = 100, TimeMs = 100, Quest = quest });
        Assert.That(SceneNotes.OfCompletedQuests(events, [], 0, 1000, 0).Count(), Is.EqualTo(notes));
    }
}
