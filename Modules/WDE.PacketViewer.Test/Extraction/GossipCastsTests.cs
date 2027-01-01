using System.Collections.Generic;
using System.Linq;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class GossipCastsTests
{
    private const uint Shaw = 47592, Master = 88712, Lieutenant = 88709, Ride = 46598;

    private static SniffEvent Cast(int packet, long time, uint spell, bool ofPlayer = true) => new()
    {
        Type = SniffEventType.SpellCast, Packet = packet, TimeMs = time, Spell = spell, Guid = ofPlayer ? "player" : "shaw", Entry = ofPlayer ? null : Shaw,
        ObjectType = ofPlayer ? UniversalHighGuid.Player : UniversalHighGuid.Creature
    };

    private static SniffEvent Stranger(int packet, long time, uint spell)
    {
        var cast = Cast(packet, time, spell);
        cast.IsOfStranger = true;
        return cast;
    }

    [TestCase(1100, false, SceneTriggerKind.GossipSelect, "88712 88709")]
    [TestCase(1100, true, SceneTriggerKind.GossipSelect, "", Description = "the creature makes the player do it with a spell")]
    [TestCase(1100, false, SceneTriggerKind.QuestAccept, "", Description = "auras of the area and the spell of the quest")]
    [TestCase(3000, false, SceneTriggerKind.GossipSelect, "", Description = "the player did it")]
    public void TheScriptOfTheGossipMakesThePlayerCast(long at, bool isOrdered, SceneTriggerKind kind, string expected)
    {
        var spells = Substitute.For<IDbcSpellService>();
        spells.Exists(default).ReturnsForAnyArgs(true);
        spells.GetSpellEffectsCount(Lieutenant).Returns(1);
        spells.GetSpellEffectTriggerSpell(Lieutenant, 0).Returns(Ride);
        List<SniffEvent> events = [Cast(2, at, Master), Cast(3, at, Lieutenant), Cast(4, at, Ride), Stranger(5, at, 2120)];
        if (isOrdered)
            events.Insert(0, Cast(1, at, 5, false));
        List<SceneStep> steps = [new() { Kind = SceneStepKind.Talk, Entry = Shaw, Actor = "shaw", Time = 0, Number = 1 }];
        var notes = new List<string>();
        GossipCasts.Add(steps, 1200, new SceneTrigger { Kind = kind, Id = 12303, Entry = Shaw, TimeMs = 1000, Description = "" }, events, spells, notes);
        Assert.That(string.Join(" ", steps.SkipLast(1).Select(s => s.Id)), Is.EqualTo(expected));
        Assert.That(notes, Has.Count.EqualTo(expected == "" ? 0 : 1));
    }

    [TestCase(new uint[0], "88709", Description = "the database doesn't know the spell of the click: it is the first one")]
    [TestCase(new[] { Master }, "88709")]
    [TestCase(new[] { 1u }, "88712 88709")]
    public void WhatTheClickDoesNotCastIsOfTheScript(uint[] ofClick, string expected)
    {
        var spells = Substitute.For<IDbcSpellService>();
        spells.Exists(default).ReturnsForAnyArgs(true);
        spells.GetSpellEffectsCount(Ride).Returns(1);
        spells.GetSpellAuraType(Ride, 0).Returns(SpellAuraType.ControlVehicle);
        List<SceneStep> steps = [new() { Kind = SceneStepKind.Emote, Entry = Shaw, Actor = "shaw", Time = 0, Number = 1 }];
        GossipCasts.Add(steps, 1200, new SceneTrigger { Kind = SceneTriggerKind.SpellClick, Id = 0, Entry = Shaw, TimeMs = 1000, Description = "" }, [Cast(2, 1100, Master), Cast(3, 1100, Lieutenant), Cast(4, 1100, Ride)], spells, [], ofClick);
        Assert.That(string.Join(" ", steps.SkipLast(1).Select(s => s.Id)), Is.EqualTo(expected));
    }
}
