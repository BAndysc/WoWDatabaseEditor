using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Test.Extraction;

public class SceneGesturesTests
{
    private const string Goon = "goon", Boss = "boss";
    private const uint Entry = 34957;
    private const int From = 100, To = 200;

    private static SniffEvent Event(int packet, SniffEventType type, string who = Goon, int? emote = null) => new() { Packet = packet, TimeMs = packet * 1000L, Type = type, Guid = who, Entry = Entry, Emote = emote };

    private static List<SceneStep> Emotes() => [new() { Kind = SceneStepKind.Emote, Entry = Entry, Actor = Goon, Time = 0, Id = 25, Packet = From }, new() { Kind = SceneStepKind.Talk, Entry = Entry, Actor = Boss, Time = 1000, Text = "Go!" }];

    [TestCase(false, 1, Description = "it goes on without the scene")]
    [TestCase(true, 2, Description = "the scene is played several times")]
    public void WhatItDoesAllTheTimeIsNoStep(bool hasLines, int left)
    {
        List<SniffEvent> events = [];
        foreach (var (packet, emote) in new[] { (60, 25), (70, 1), (80, 11), (210, 25), (220, 1) })
        {
            events.Add(Event(packet, SniffEventType.Emote, emote: emote));
            if (hasLines)
                events.Add(Event(packet + 1, SniffEventType.Chat, Boss));
        }
        events.Insert(events.FindIndex(e => e.Packet > To), Event(From, SniffEventType.Emote, emote: 25));
        var steps = Emotes();
        SceneGestures.Remove(steps, events, From, To);
        Assert.That(steps, Has.Count.EqualTo(left));
    }

    [TestCase(5, 2, Description = "other plays of the scene")]
    [TestCase(12, 1, Description = "it shakes its fist all day")]
    public void OneGestureAllTheTimeIsNoStep(int times, int left)
    {
        List<SniffEvent> events = [.. Enumerable.Range(0, times).Select(i => Event(To + 1 + i * 2, SniffEventType.Emote, emote: 45))];
        var steps = Emotes();
        SceneGestures.Remove(steps, events, From, To);
        Assert.That(steps, Has.Count.EqualTo(left));
    }

    [TestCase(0, 0, Description = "it always turns and scolds then")]
    [TestCase(1500, 1, Description = "each time after another pause")]
    public void AGestureAfterAnotherDeedIsAStepOfARoutine(int later, int leftOut)
    {
        List<SniffEvent> events = [];
        foreach (var (packet, index) in new[] { 10, 40, 100, 140, 190 }.Select((packet, index) => (packet, index)))
        {
            events.Add(Event(packet, SniffEventType.Turn));
            events.Add(new SniffEvent { Packet = packet, TimeMs = packet * 1000L + 1200 + index * later, Type = SniffEventType.Emote, Guid = Goon, Entry = Entry, Emote = 5 });
            events.Add(new SniffEvent { Packet = packet, TimeMs = packet * 1000L + 3600 + 2 * index * later, Type = SniffEventType.Emote, Guid = Goon, Entry = Entry, Emote = 397 });
        }
        List<SceneStep> steps = [new() { Kind = SceneStepKind.Emote, Entry = Entry, Actor = Goon, Time = 0, Id = 5, Packet = 100 }];
        SceneGestures.Remove(steps, events, 100, 105);
        Assert.That(1 - steps.Count, Is.EqualTo(leftOut));
    }

    [TestCase(75, 220, 0, Description = "it is silent for long before and after")]
    [TestCase(98, 220, 3, Description = "it goes on without the scene")]
    [TestCase(75, 145, 3, Description = "it goes on after it")]
    public void ARoundOfGesturesIsAPartOfTheScene(int lastBefore, int firstAfter, int leftOut)
    {
        // (inside: 110, 120 and 130 s, the last packet of the scene is 140)
        List<SniffEvent> events = [.. new[] { (60, 25), (70, 1), (lastBefore, 11), (110, 25), (120, 1), (130, 25), (firstAfter, 25), (firstAfter + 10, 1) }.Select(e => Event(e.Item1, SniffEventType.Emote, emote: e.Item2))];
        List<SceneStep> steps = [.. new[] { 110, 120, 130 }.Select(packet => new SceneStep { Kind = SceneStepKind.Emote, Entry = Entry, Actor = Goon, Time = packet * 1000, Id = 25, Packet = packet })];
        SceneGestures.Remove(steps, events, From, 140);
        Assert.That(3 - steps.Count, Is.EqualTo(leftOut));
    }

    [TestCase(false, 1, Description = "it talks all day")]
    [TestCase(true, 2, Description = "the scene is played twice")]
    public void WhoSaysItWithoutTheSceneToo(bool isPlayedTwice, int left)
    {
        const string king = "king", mad = "mad";
        List<SceneStep> steps =
        [
            new() { Kind = SceneStepKind.Talk, Entry = 1, Actor = king, Time = 0, Text = "What a party!" }, new() { Kind = SceneStepKind.Talk, Entry = 2, Actor = mad, Time = 2000, Text = "The sky is falling!" }
        ];
        List<SniffEvent> events = [new() { Packet = 5, TimeMs = 5000, Type = SniffEventType.Chat, Guid = mad, Entry = 2, Text = "The sky is falling!" }];
        if (isPlayedTwice)
            events.Insert(0, new() { Packet = 3, TimeMs = 3000, Type = SniffEventType.Chat, Guid = king, Entry = 1, Text = "What a party!" });
        SceneChatter.Remove(steps, events, king, From, To);
        Assert.That(steps, Has.Count.EqualTo(left));
    }

    [TestCase(10, 1, Description = "it raises its rifle all the time")]
    [TestCase(2, 5, Description = "it belongs to the scene")]
    public void WhatTheMainActorChangesAllTheTimeIsNoStep(int castsOutside, int left)
    {
        const string marine = "marine";
        const uint ready = 88777;
        SceneStep Aim(SceneStepKind kind, long time) => new() { Kind = kind, Entry = 1, Actor = marine, Time = time, Id = ready, TargetsSelf = true };
        List<SceneStep> steps = [new() { Kind = SceneStepKind.Talk, Entry = 1, Actor = marine, Time = 0, Text = "Go!" }, Aim(SceneStepKind.Cast, 1000), Aim(SceneStepKind.RemoveAura, 2000), Aim(SceneStepKind.Cast, 3000), Aim(SceneStepKind.Cast, 5000)];
        List<SniffEvent> events = [.. Enumerable.Range(0, castsOutside).Select(i => new SniffEvent { Packet = To + i + 1, TimeMs = 5000 + i * 10_000, Type = SniffEventType.SpellCast, Guid = marine, Entry = 1, Spell = ready })];
        SceneChatter.Remove(steps, events, marine, From, To);
        Assert.That(steps, Has.Count.EqualTo(left));
    }

    [TestCase(5, 1, Description = "it throws clubs all day")]
    [TestCase(1, 2, Description = "maybe another play")]
    public void WhoCastsTheSameAllTheTimeIsNoActor(int castsOutside, int left)
    {
        const string king = "king", giant = "giant";
        const uint club = 55290;
        List<SceneStep> steps =
        [
            new() { Kind = SceneStepKind.Talk, Entry = 1, Actor = king, Time = 0, Text = "What a party!" }, new() { Kind = SceneStepKind.Cast, Entry = 2, Actor = giant, Time = 2000, Id = club }
        ];
        List<SniffEvent> events = [.. Enumerable.Range(0, castsOutside).Select(i => new SniffEvent { Packet = To + i + 1, TimeMs = 5000 + i * 10_000, Type = SniffEventType.SpellCast, Guid = giant, Entry = 2, Spell = club })];
        SceneChatter.Remove(steps, events, king, From, To);
        Assert.That(steps, Has.Count.EqualTo(left));
    }

    [Test]
    public void TheWeaponPoseInAFightIsNoStep()
    {
        static SceneStep Pose(long time, uint id) => new() { Kind = SceneStepKind.EmoteState, Entry = Entry, Actor = Goon, Time = time, Id = id };
        List<SceneStep> steps = [Pose(1000, 27), Pose(5000, 0), Pose(9000, 27), Pose(12000, 0), Pose(40000, 10)];
        SceneFights.RemoveEmoteStates(steps, [new() { Type = SniffEventType.CombatEnter, Guid = Goon, TimeMs = 5000 }, new() { Type = SniffEventType.CombatExit, Guid = Goon, TimeMs = 30000 }], 0);
        Assert.That(steps.Select(s => s.Time), Is.EqualTo(new[] { 1000, 5000, 40000 }), "the first one stands until the fight begins");
    }

    [TestCase(1000, 1, Description = "the fight begins")]
    [TestCase(9000, 3, Description = "nobody fights then")]
    public void TheFlagsOfAFightAreNoSteps(int fightsAt, int left)
    {
        List<SceneStep> steps =
        [
            new() { Kind = SceneStepKind.RemoveNpcFlags, Entry = Entry, Actor = Goon, Time = 1000, Id = 1 }, new() { Kind = SceneStepKind.Talk, Entry = Entry, Actor = Goon, Time = 1000, Text = "Mine!" },
            new() { Kind = SceneStepKind.AddNpcFlags, Entry = Entry, Actor = Goon, Time = 30000, Id = 1 }
        ];
        SceneFights.RemoveFlags(steps, [new() { Type = SniffEventType.CombatEnter, Guid = Goon, TimeMs = fightsAt }, new() { Type = SniffEventType.CombatExit, Guid = Goon, TimeMs = 30000 }], 0);
        Assert.That(steps.Count, Is.EqualTo(left));
    }
}
