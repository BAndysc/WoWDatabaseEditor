using System.Collections.Generic;
using System.Linq;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

/// <summary>What is in the packets of a scene, but no part of its script.</summary>
public class SceneEndTests
{
    private const uint A = 7, B = 8, Spell = 500, Menu = 60;

    private static SniffEvent Event(int packet, SniffEventType type, uint entry = A, string? text = null) => new()
    {
        Packet = packet, TimeMs = packet * 100, Type = type, Guid = GuidOf(entry), Entry = entry, ObjectType = UniversalHighGuid.Creature, Text = text
    };

    private static string GuidOf(uint entry) => entry == A ? "a" : "b";

    private static SceneStep Step(int packet, uint entry, SceneStepKind kind = SceneStepKind.Talk, uint? target = null) =>
        new() { Kind = kind, Entry = entry, Actor = GuidOf(entry), Time = packet * 100, Packet = packet, Text = "x", TargetEntry = target };

    private static SniffEvent Cast(int packet, uint target) =>
        new() { Packet = packet, TimeMs = packet * 100, Type = SniffEventType.SpellCast, Guid = "p", ObjectType = UniversalHighGuid.Player, Spell = Spell, Target = GuidOf(target) };

    private static NextScene? NextOf(List<SceneStep> steps, SceneTrigger? trigger, params SniffEvent[] events) => SceneEnd.RemoveNext(steps, events, ["a", "b"], trigger, 100);

    [TestCase(null, 1)]
    [TestCase(B, 3, Description = "the first one speaks to it")]
    public void WhoActsOnlyAfterASpellOfThePlayerHasItsOwnScene(uint? target, int left)
    {
        List<SceneStep> steps = [Step(1, A, target: target), Step(6, B), Step(8, B)];
        var next = NextOf(steps, null, Cast(5, B));
        Assert.That(steps, Has.Count.EqualTo(left));
        Assert.That(next?.Packet, Is.EqualTo(target == null ? 5 : null));
    }

    [Test]
    public void TheServerCastsOnWhoIsNotThereYet()
    {
        List<SceneStep> steps = [Step(1, A), Step(8, B)];
        SniffEvent spawn = new() { Packet = 6, TimeMs = 500, Type = SniffEventType.Spawn, Guid = GuidOf(B), Entry = B, ObjectType = UniversalHighGuid.Creature };
        Assert.That(NextOf(steps, null, Cast(5, B), spawn), Is.Null);
        Assert.That(NextOf(steps, null, spawn, Cast(7, B)), Is.Not.Null);
    }

    [Test]
    public void TheSceneGoesOnWhenTheSameActorAnswers()
    {
        List<SceneStep> steps = [Step(1, A), Step(6, A), Step(8, B)];
        Assert.That(NextOf(steps, null, Cast(5, A)), Is.Null);
        Assert.That(steps, Has.Count.EqualTo(3));
    }

    [TestCase(0u, 1)]
    [TestCase(1u, 2, Description = "another option")]
    public void TheSameGossipOnceMoreIsTheNextPlay(uint option, int left)
    {
        SniffEvent Select(int packet, uint selected) => new() { Packet = packet, TimeMs = packet * 100, Type = SniffEventType.GossipSelect, Guid = "a", Entry = A, Id = Menu, OptionId = selected, ObjectType = UniversalHighGuid.Creature };
        List<SceneStep> steps = [Step(3, A), Step(6, A)];
        NextOf(steps, SceneTrigger.Of(Select(2, 0)), Select(2, 0), Select(5, option));
        Assert.That(steps, Has.Count.EqualTo(left));
    }

    [Test]
    public void AFearIsNoWayOfAScript()
    {
        var spells = Substitute.For<IDbcSpellService>();
        spells.Exists(Spell).Returns(true);
        spells.GetSpellEffectsCount(Spell).Returns(1);
        spells.GetSpellAuraType(Spell, 0).Returns(SpellAuraType.ModFear);
        List<SceneStep> steps = [Step(1, A, SceneStepKind.Move), Step(5, A, SceneStepKind.Move), Step(9, A, SceneStepKind.Move)];
        SniffEvent Aura(int packet, SniffEventType type) => new() { Packet = packet, TimeMs = packet * 100, Type = type, Guid = "a", Entry = A, Spell = Spell };
        var left = SceneFear.RemoveMoves(steps, [Aura(4, SniffEventType.AuraApplied), Aura(8, SniffEventType.AuraRemoved)], 0, spells);
        Assert.That(left.Single().Count, Is.EqualTo(1));
        Assert.That(steps.Select(s => s.Packet), Is.EqualTo(new[] { 1, 9 }));
    }

    [Test]
    public void ALongWayIsNoFear()
    {
        var spells = Substitute.For<IDbcSpellService>();
        spells.Exists(Spell).Returns(true);
        spells.GetSpellEffectsCount(Spell).Returns(1);
        spells.GetSpellAuraType(Spell, 0).Returns(SpellAuraType.ModConfuse);
        List<SceneStep> steps = [new() { Kind = SceneStepKind.Move, Entry = A, Actor = "a", Time = 500, MovesMs = 106_000 }];
        SceneFear.RemoveMoves(steps, [new SniffEvent { Packet = 4, TimeMs = 400, Type = SniffEventType.AuraApplied, Guid = "a", Entry = A, Spell = Spell, DurationMs = 5000 }], 0, spells);
        Assert.That(steps, Has.Count.EqualTo(1));
    }

    [TestCase(true, 20, 1)]
    [TestCase(true, 5, 3, Description = "it only moves in the scene")]
    [TestCase(false, 20, 3, Description = "it is no companion")]
    public void ACompanionFollowsThePlayer(bool isOfPlayer, int otherMoves, int left)
    {
        List<SceneStep> steps = [Step(1, A), Step(2, A, SceneStepKind.Move), Step(3, A, SceneStepKind.Turn)];
        var objects = new Dictionary<string, SniffObjectInfo> { ["a"] = new() { Guid = "a", Entry = A, SummonedByPlayer = isOfPlayer } };
        SceneFollowers.RemoveMoves(steps, [Event(2, SniffEventType.Move), .. Enumerable.Range(10, otherMoves).Select(i => Event(i, SniffEventType.Move))], objects, 1, 5);
        Assert.That(steps, Has.Count.EqualTo(left));
    }

    /// <summary>The player goes 10 yd per second along the x axis, and the creature with it.</summary>
    [TestCase(-10, 0, 1, 1)]
    [TestCase(10, 0, 1, 2, Description = "it shows the way")]
    [TestCase(-10, 60, 1, 2, Description = "it is somewhere else")]
    [TestCase(-10, 0, 0, 2, Description = "one order for all of the way")]
    public void WhoFliesBehindThePlayerFollowsIt(float ahead, float beside, int waits, int left)
    {
        List<SceneStep> steps = [Step(1, A), new() { Kind = SceneStepKind.Move, Entry = A, Actor = "a", Time = 0, Packet = 2 }];
        var objects = new Dictionary<string, SniffObjectInfo> { ["a"] = new() { Guid = "a", Entry = A, SummonedByPlayer = true } };
        var move = Event(2, SniffEventType.Move);
        (move.TimeMs, move.DurationMs, move.From, move.Position) = (10_000, 8000, [100 + ahead, beside, 0], [180 + ahead, beside, 0]);
        move.Waits = [.. Enumerable.Repeat(343u, waits)];
        var player = new PlayerTrack();
        for (int time = 0; time <= 30_000; time += 500)
            player.Add(time, new ScenePosition(time / 100f, 0, 0));
        SceneFollowers.RemoveMoves(steps, [move], objects, 1, 5, player);
        Assert.That(steps, Has.Count.EqualTo(left));
    }

    [TestCase(false, new[] { SceneStepKind.Follow, SceneStepKind.Cast }, Description = "where it stands in the end is up to the player")]
    [TestCase(true, new[] { SceneStepKind.Follow, SceneStepKind.Cast, SceneStepKind.Move, SceneStepKind.Talk }, Description = "it goes somewhere to say something")]
    public void WhoGoesBehindThePlayerAllTheTimeIsToldToFollow(bool speaks, SceneStepKind[] kinds)
    {
        List<SceneStep> steps = [Step(1, A, SceneStepKind.Cast), Step(2, A, SceneStepKind.Move), Step(3, A, SceneStepKind.Turn), .. Enumerable.Range(4, 5).Select(i => Step(i, A, SceneStepKind.Emote)), Step(10, A, SceneStepKind.Move), Step(11, A, SceneStepKind.Move)];
        if (!speaks)
            steps.Add(Step(1200, A, SceneStepKind.Despawn));
        else
        {
            steps.RemoveAll(s => s.Kind == SceneStepKind.Emote);
            steps.Add(Step(12, A));
        }
        var objects = new Dictionary<string, SniffObjectInfo> { ["a"] = new() { Guid = "a", Entry = A, SummonedByPlayer = true } };
        var player = new PlayerTrack();
        for (int time = 0; time <= 40_000; time += 500)
            player.Add(time, new ScenePosition(time / 100f, 0, 0));
        SniffEvent[] moves = [Behind(2, 10_000), Behind(10, 20_000), Event(11, SniffEventType.Move)];
        moves[^1].TimeMs = 60_000;
        SceneFollowers.RemoveMoves(steps, moves, objects, 1, 12, player);
        Assert.That(steps.Select(s => s.Kind), Is.EqualTo(kinds));

        static SniffEvent Behind(int packet, int time)
        {
            var move = Event(packet, SniffEventType.Move);
            (move.TimeMs, move.DurationMs, move.From, move.Position, move.Waits) = (time, 8000, [time / 100f - 10, 0, 0], [time / 100f + 70, 0, 0], [343]);
            return move;
        }
    }

    [TestCase(1, true)]
    [TestCase(2, false)]
    public void OneOffLinesOfACompanionHaveNoTimer(int times, bool isOnce)
    {
        var events = Enumerable.Range(1, times).Select(i => Event(i, SniffEventType.Chat, text: "x")).ToList();
        Assert.That(SceneFollowers.SaysOnce([events[0]], events, new SniffObjectInfo { Guid = "a", SummonedByPlayer = true }), Is.EqualTo(isOnce));
    }

    [TestCase(50f, true)]
    [TestCase(1f, false)]
    public void OtherSpawnsWhichGoSomewhereElseAreTold(float distance, bool isTold)
    {
        var way = new SceneStep { Kind = SceneStepKind.Move, Entry = A, Actor = "a", Time = 2000, Packet = 20, Position = [0, 0, 0] };
        SniffEvent Other(int packet, SniffEventType type) => new() { Packet = packet, TimeMs = packet * 100, Type = type, Guid = "c", Entry = A, Text = "x", Position = [distance, 0, 0] };
        Assert.That(SceneNotes.OfOtherPlaces([Other(50, SniffEventType.Chat), Other(70, SniffEventType.Move)], [Step(0, A), way], new Dictionary<string, SniffObjectInfo>()).Any(),
            Is.EqualTo(isTold));
    }

    [TestCase(200f, true)]
    [TestCase(20f, false, Description = "they stand together")]
    public void OneWayIsNotForSpawnsWhichStandElsewhere(float distance, bool isTold)
    {
        SniffObjectInfo At(string guid, float x) => new() { Guid = guid, Entry = A, ObjectType = UniversalHighGuid.Creature, FirstPosition = [x, 0, 0] };
        var way = new SceneStep { Kind = SceneStepKind.Move, Entry = A, Actor = "a", Time = 2000, Packet = 20, Position = [5, 0, 0] };
        Assert.That(SceneNotes.OfOtherPlaces([], [way], new Dictionary<string, SniffObjectInfo> { ["a"] = At("a", 0), ["b"] = At("b", distance) }).Any(), Is.EqualTo(isTold));
    }

    /// <summary>The player takes a quest of somebody else while the actors talk.</summary>
    [TestCase(true, 2)]
    [TestCase(false, 1)]
    public void AQuestOfAnotherCreatureDoesNotEndTheScene(bool isOfOther, int left)
    {
        const uint quest = 11630;
        List<SceneStep> steps = [Step(1, A), Step(6, B)];
        List<SniffEvent> events = [new SniffEvent { Packet = 5, TimeMs = 500, Type = SniffEventType.QuestAccept, Quest = quest }];
        SceneEnd.RemoveNext(steps, events, ["a", "b"], null, 100, new HashSet<uint>(isOfOther ? [quest] : []));
        Assert.That(steps, Has.Count.EqualTo(left));
    }

    /// <summary>The player takes the next quest while the other one is on its way to answer.</summary>
    [TestCase(20, 1)]
    [TestCase(80, 2)]
    public void WhoActsMuchLaterDoesNotAnswer(int packet, int left)
    {
        List<SceneStep> steps = [Step(1, A), Step(packet, B)];
        RemoveNext(steps, Event(1, SniffEventType.Chat), Event(5, SniffEventType.QuestAccept));
        Assert.That(steps, Has.Count.EqualTo(left));
    }

    private static void RemoveNext(List<SceneStep> steps, params SniffEvent[] events) => NextOf(steps, null, events);
}
