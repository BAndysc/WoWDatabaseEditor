using System.Collections.Generic;
using NUnit.Framework;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class SilentAnswerTests
{
    private const uint Entry = 26701, Spell = 47403, Quest = 12068;

    private static SniffEvent Event(int packet, long time, SniffEventType type, uint? spell = null, uint? quest = null) =>
        new() { Packet = packet, TimeMs = time, Type = type, Guid = "giver", Entry = Entry, ObjectType = UniversalHighGuid.Creature, Spell = spell, Quest = quest, Map = 1, Text = type == SniffEventType.Chat ? "Go!" : null };

    private static SilentAnswer? Find(params SniffEvent[] after)
    {
        var accept = Event(10, 200_000, SniffEventType.QuestAccept, quest: Quest);
        List<SniffEvent> events = [Event(1, 150_000, SniffEventType.SpellCast, 5), accept, .. after];
        return SilentAnswer.Find(events, Entry, SceneTrigger.Of(accept)!, 1000);
    }

    [Test]
    public void AllWhatItDoesThenBelongsToTheAnswer()
    {
        var answer = Find(Event(11, 200_100, SniffEventType.Turn), Event(12, 200_200, SniffEventType.SpellCast, Spell), Event(13, 202_000, SniffEventType.Despawn), Event(14, 220_000, SniffEventType.Move))!.Value;
        Assert.That((answer.FromPacket, answer.ToPacket), Is.EqualTo((11, 13)));
        Assert.That(answer.Spells, Is.EqualTo(new[] { Spell }));
    }

    [Test]
    public void ALineMakesItAScene() => Assert.That(Find(Event(11, 200_100, SniffEventType.SpellCast, Spell), Event(12, 201_000, SniffEventType.Chat)), Is.Null);

    [Test]
    public void WhatItCastsAnywayIsNoAnswer() => Assert.That(Find(Event(11, 200_100, SniffEventType.SpellCast, 5)), Is.Null);

    [Test]
    public void ALateCastIsNoAnswer() => Assert.That(Find(Event(11, 203_000, SniffEventType.SpellCast, Spell)), Is.Null);
}
