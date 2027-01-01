using System.Collections.Generic;
using System.Linq;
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

    [TestCase(205_000, 13)]
    [TestCase(215_000, 12, Description = "it has nothing to do with it any more")]
    public void TheEndOfTheCreatureCanComeLater(long despawn, int last)
    {
        var answer = Find(Event(11, 200_050, SniffEventType.QuestKillCredit), Event(12, 200_100, SniffEventType.SpellCast, Spell), Event(13, despawn, SniffEventType.Despawn))!.Value;
        Assert.That((answer.FromPacket, answer.ToPacket), Is.EqualTo((11, last)), "the credit belongs to it, too");
    }

    [Test]
    public void ALineMakesItAScene() => Assert.That(Find(Event(11, 200_100, SniffEventType.SpellCast, Spell), Event(12, 201_000, SniffEventType.Chat)), Is.Null);

    [Test]
    public void WhatItCastsAnywayIsNoAnswer() => Assert.That(Find(Event(11, 200_100, SniffEventType.SpellCast, 5)), Is.Null);

    [Test]
    public void ALateCastIsNoAnswer() => Assert.That(Find(Event(11, 203_000, SniffEventType.SpellCast, Spell)), Is.Null);

    [TestCase(200_100, 200_400, Description = "it attacks after it has changed")]
    [TestCase(200_400, 200_100, Description = "it attacks, and then it changes")]
    public void WhoBecomesAnotherCreatureCanFight(long change, long fight)
    {
        var changed = Event(change < fight ? 11 : 12, change, SniffEventType.EntryChanged);
        changed.Id = 42034;
        SniffEvent[] events = [changed, Event(change < fight ? 12 : 11, fight, SniffEventType.CombatEnter), Event(13, 200_600, SniffEventType.SpellCast, Spell)];
        var answer = Find([.. events.OrderBy(e => e.Packet)])!.Value;
        Assert.That((answer.Becomes, answer.Spells.Count), Is.EqualTo((42034u, 0)), "its cast is of the fight");
        Assert.That((answer.FromPacket, answer.ToPacket), Is.EqualTo((changed.Packet, changed.Packet)));
    }

    [Test]
    public void WhoBecomesAnotherCreatureCanSpeakAsWell()
    {
        SniffEvent changed = Event(11, 200_100, SniffEventType.EntryChanged), back = Event(13, 204_000, SniffEventType.EntryChanged);
        (changed.Id, back.Id) = (43996, Entry);
        Assert.That(Find(changed, Event(12, 200_100, SniffEventType.Chat))!.Value.Becomes, Is.EqualTo(43996));
        Assert.That(Find(changed, Event(12, 200_100, SniffEventType.CombatEnter), Event(13, 200_500, SniffEventType.Chat), Event(14, 202_000, SniffEventType.Chat))!.Value.ToPacket, Is.EqualTo(13), "the rest is of the fight");
        Assert.That(Find(back), Is.Null, "it only becomes again what it was");
    }

    [Test]
    public void AFightAloneIsNoAnswer() => Assert.That(Find(Event(11, 200_100, SniffEventType.SpellCast, Spell), Event(12, 200_200, SniffEventType.CombatEnter)), Is.Null);

    /// <summary>It casts all the time in its fights as well, but at once after its option there is a cast each time.</summary>
    [Test]
    public void TheOwnOptionsCountHoweverOftenItCasts()
    {
        List<SniffEvent> events = [Event(1, 1000, SniffEventType.SpellCast, 5), Event(2, 9000, SniffEventType.SpellCast, 5), Option(3, 20_000, "Take me back."), Event(4, 20_100, SniffEventType.SpellCast, Spell), Option(5, 90_000, "Who are you?")];
        var cause = DeedCause.OfOwnOptions(EventsOfEntry.Of(events, Entry), 1000).Single();
        Assert.That((cause.Trigger.OptionText, cause.Times, cause.All), Is.EqualTo(("Take me back.", 1, 1)));

        static SniffEvent Option(int packet, long time, string text)
        {
            var option = Event(packet, time, SniffEventType.GossipSelect);
            option.Text = text;
            return option;
        }
    }

    [TestCase(100, true)]
    [TestCase(5000, false, Description = "the player uses something on it later")]
    public void TheSpellOfTheClickIsNoOtherDeed(int after, bool isOfClick)
    {
        SniffEvent[] events =
        [
            new() { Type = SniffEventType.PlayerSpellClick, Entry = 38111, Guid = "clucker", ObjectType = UniversalHighGuid.Creature, TimeMs = 0 },
            new() { Type = SniffEventType.SpellCast, Spell = 71170, Guid = "player", ObjectType = UniversalHighGuid.Player, Targets = ["clucker"], TimeMs = after }
        ];
        Assert.That(SilentAnswerReader.IsOfClick(events, 38111, 71170), Is.EqualTo(isOfClick));
    }
}
