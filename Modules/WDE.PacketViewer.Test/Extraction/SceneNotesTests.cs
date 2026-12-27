using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class SceneNotesTests
{
    private const uint Spell = 500;

    private static SniffEvent Of(int packet, long time, SniffEventType type, string guid = "a") =>
        new() { Packet = packet, TimeMs = time, Type = type, Guid = guid, Entry = 7, ObjectType = UniversalHighGuid.Creature, Text = "x" };

    private static SniffEvent Cast(int packet, long time, string target) =>
        new() { Packet = packet, TimeMs = time, Type = SniffEventType.SpellCast, Guid = "p", ObjectType = UniversalHighGuid.Player, Spell = Spell, Target = target };

    private static List<string> NotesOf(params SniffEvent[] events) => SceneNotes.OfPlayer(events, new HashSet<string> { "a" }, 1, 100, 0).ToList();

    [TestCase("a b c a b", true)]
    [TestCase("a b a c d", false, Description = "one line which is said again")]
    [TestCase("a a a a", false, Description = "a shout")]
    public void AConversationWhichStartsAgainIsTold(string lines, bool isTold)
    {
        var steps = lines.Split(' ').Select((line, i) => new SceneStep { Kind = SceneStepKind.Talk, Entry = 7, Actor = line, Time = i * 1000, Packet = i, Text = line }).ToList();
        Assert.That(SceneNotes.OfRepeats(steps).Any(), Is.EqualTo(isTold));
    }

    [Test]
    public void TheSpellsWhichTheActorsAnswerAreOneNote()
    {
        var notes = NotesOf(Of(1, 0, SniffEventType.Chat), Cast(2, 5000, "a"), Of(3, 5100, SniffEventType.Chat), Cast(4, 9000, "a"), Of(5, 9100, SniffEventType.Chat));
        Assert.That(notes.Single(), Does.Contain("5000 ms (packet 2), 9000 ms (packet 4)"));
    }

    [Test]
    public void WhatHasNoAnswerOrBelongsToAFightIsNotTold()
    {
        Assert.That(NotesOf(Of(1, 0, SniffEventType.Chat), Cast(2, 5000, "a"), Of(3, 9000, SniffEventType.Chat)), Is.Empty);
        Assert.That(NotesOf(Of(1, 0, SniffEventType.Chat), Cast(2, 5000, "b"), Of(3, 5100, SniffEventType.Chat)), Is.Empty);
        Assert.That(NotesOf(Of(1, 0, SniffEventType.Chat), Cast(2, 5000, "a"), Of(3, 5100, SniffEventType.CombatEnter), Of(4, 5200, SniffEventType.Chat)), Is.Empty);
    }

    [TestCase(0, 0)]
    [TestCase(5000, 1)]
    public void AFightInTheMiddleIsTold(long fight, int notes) =>
        Assert.That(SceneNotes.OfFights([Of(1, 0, SniffEventType.Chat), Of(2, fight, SniffEventType.CombatEnter)], new HashSet<string> { "a" }, 1, 100, 0).Count(), Is.EqualTo(notes));

    [TestCase(SniffEventType.VehicleExit, 1)]
    [TestCase(SniffEventType.Emote, 0)]
    public void ARideIsTold(SniffEventType type, int notes) =>
        Assert.That(SceneNotes.OfVehicles([Of(1, 0, type)], new HashSet<string> { "a" }, 1, 100, 0).Count(), Is.EqualTo(notes));

    [Test]
    public void TheSpellOfAPlayerRightBeforeStartsTheScene()
    {
        SceneTrigger? Find(long time) => SceneTrigger.Find([Cast(1, time, "a"), Of(2, 5000, SniffEventType.Emote), Of(3, 6000, SniffEventType.Chat)], "a", new HashSet<string> { "a" }, 6000);
        Assert.That(Find(4900), Is.EqualTo(Find(4900)! with { Kind = SceneTriggerKind.UseItem, Id = Spell, HitsMainActor = true }));
        Assert.That(Find(3000), Is.Null);
    }
}
