using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.Common.Services.Mcp;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Drafts.Models;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

/// <summary>A creature speaks, the player kicks a ball at the goal, and the goal answers.</summary>
public class SceneAnswersTests
{
    private const uint Coach = 7, Goal = 8, Kick = 70052, Answer = 70062;

    private static readonly Dictionary<string, SniffObjectInfo> Objects = new()
    {
        ["coach"] = new() { Entry = Coach, ObjectType = UniversalHighGuid.Creature }, ["goal"] = new() { Entry = Goal, ObjectType = UniversalHighGuid.Creature }, ["other"] = new() { Entry = Goal, ObjectType = UniversalHighGuid.Creature }
    };

    private static SniffEvent KickAt(long time, string goal = "goal") =>
        new() { Type = SniffEventType.SpellCast, ObjectType = UniversalHighGuid.Player, Guid = "player", Spell = Kick, Targets = [goal], TimeMs = time };

    private static SniffEvent AnswerAt(long time, string goal = "goal") =>
        new() { Type = SniffEventType.SpellCast, ObjectType = UniversalHighGuid.Creature, Guid = goal, Entry = Goal, Spell = Answer, TimeMs = time };

    private static SceneStep Says(long time) => new() { Kind = SceneStepKind.Talk, Entry = Coach, Actor = "coach", Time = time, Text = "Kick it!", TargetsSelf = true };

    private static SceneStep Answers(long time) => new() { Kind = SceneStepKind.Cast, Entry = Goal, Actor = "goal", Time = time, Id = Answer, TargetsSelf = true };

    private static void Mark(IReadOnlyList<SceneStep> steps, params SniffEvent[] events) => SceneAnswers.Mark(steps, [.. events.OrderBy(e => e.TimeMs)], 0, ["coach", "goal"], Objects);

    [TestCase(6500, 6530, true)]
    [TestCase(5000, 6530, false, Description = "too late for an answer")]
    [TestCase(6600, 6530, false, Description = "before the hit")]
    [TestCase(100, 130, false, Description = "it is what starts the scene")]
    public void WhatComesRightAfterAHitIsItsAnswer(long kick, long answer, bool isAnswer)
    {
        List<SceneStep> steps = [Says(0), Answers(answer)];
        Mark(steps, KickAt(kick), AnswerAt(answer));
        Assert.That(steps[1].Hit?.Spell, Is.EqualTo(isAnswer ? Kick : (uint?)null));
    }

    [Test]
    public void MostHitsOnOthersHaveNoAnswerSoItIsChance()
    {
        List<SceneStep> steps = [Says(0), Answers(6530)];
        Mark(steps, KickAt(6500), AnswerAt(6530), KickAt(20_000, "other"), KickAt(30_000, "other"));
        Assert.That(steps[1].Hit, Is.Null);
    }

    [Test]
    public async Task TheDraftWaitsForTheHit()
    {
        List<SceneStep> steps = [Says(0), Answers(6530)];
        Mark(steps, KickAt(6500), AnswerAt(6530));
        var script = (await Draft(steps)).Single(d => d.EntryOrGuid == Goal).Script.Events;
        Assert.That(script.Select(e => e.Id), Is.EqualTo(new[] { SmartEventType.SpellHit }), "nobody has to start it");
        Assert.That(script[0].Params[0], Is.EqualTo(Kick));
        Assert.That(script[0].Actions!.Select(a => a.Id), Is.EqualTo(new[] { SmartActionType.Cast }));
    }

    [Test]
    public async Task EachHitHasTheSameAnswer()
    {
        List<SceneStep> steps = [Says(0), Answers(6530), new() { Kind = SceneStepKind.Emote, Entry = Goal, Actor = "goal", Time = 8000, Id = 5, TargetsSelf = true }, Answers(9010)];
        Mark(steps, KickAt(6500), AnswerAt(6530), KickAt(9000), AnswerAt(9010));
        var script = (await Draft(steps)).Single(d => d.EntryOrGuid == Goal).Script.Events;
        Assert.That(script.Select(e => e.Id), Is.EqualTo(new[] { SmartEventType.DataSet, SmartEventType.SpellHit }));
        Assert.That(script[0].Actions!.Any(a => a.Id == SmartActionType.Cast), Is.False);
        Assert.That(script[1].Actions!.Count, Is.EqualTo(1));
    }

    [TestCase(1, true)]
    [TestCase(4, false, Description = "the others were summoned and did not do it")]
    public async Task WhoIsSummonedStartsOnItsOwn(int summoned, bool startsOnItsOwn)
    {
        var objects = new Dictionary<string, SniffObjectInfo>(Objects) { ["goal"] = new() { Entry = Goal, ObjectType = UniversalHighGuid.Creature, CreatedBySpell = 66322 } };
        List<SniffEvent> events = [.. Enumerable.Range(1, summoned).Select(i => new SniffEvent { Type = SniffEventType.Spawn, Guid = i == 1 ? "goal" : $"goal{i}", Entry = Goal, TimeMs = 5000 }), AnswerAt(6530)];
        var step = Answers(6530);
        step.AppearedAt = 5000;
        List<SceneStep> steps = [Says(0), step];
        SceneArrivals.Mark(steps, events, ["coach", "goal"], objects);
        var script = (await Draft(steps)).Single(d => d.EntryOrGuid == Goal).Script.Events;
        Assert.That(script.Single().Id, Is.EqualTo(startsOnItsOwn ? SmartEventType.JustSummoned : SmartEventType.DataSet));
    }

    [Test]
    public async Task WhomAPlayerSteersNeedsTheFlagForIt([Values] bool isControlled)
    {
        var step = Answers(6530);
        step.WhileControlled = isControlled;
        var script = (await Draft([Says(0), step])).Single(d => d.EntryOrGuid == Goal).Script.Events;
        Assert.That(script.Select(e => e.Flags?.HasFlag(SmartEventFlags.WhileCharmed) == true), Is.All.EqualTo(isControlled));
    }

    [TestCase(9500, "goal", true)]
    [TestCase(5000, "goal", false, Description = "long before")]
    [TestCase(9500, "other", false, Description = "another vehicle")]
    public void AVehicleGoesWithItsRider(long exit, string vehicle, bool isLeft)
    {
        const string rider = "player";
        var objects = new Dictionary<string, SniffObjectInfo>(Objects) { ["goal"] = new() { Entry = Goal, ObjectType = UniversalHighGuid.Vehicle, SummonedBy = rider, SummonedByPlayer = true } };
        List<SceneStep> steps = [new() { Kind = SceneStepKind.Despawn, Entry = Goal, Actor = "goal", Time = 9900, Packet = 9900 }];
        SceneRides.Mark(steps, [new() { Type = SniffEventType.VehicleEnter, Guid = rider, Target = vehicle, TimeMs = 1000, Packet = 1000 },
            new() { Type = SniffEventType.VehicleExit, Guid = rider, TimeMs = exit, Packet = (int)exit },
            new() { Type = SniffEventType.Despawn, Guid = "goal", TimeMs = 9900, Packet = 9900 }], objects);
        Assert.That(steps[0].IsLeftByRider, Is.EqualTo(isLeft));
    }

    [TestCase(9400, null, false)]
    [TestCase(7000, null, true, Description = "gets out later, by hand")]
    [TestCase(9400, 9450, true, Description = "a spell lets them out")]
    public void ARideEndsWithItsWay(long arrives, int? castsAt, bool isLeft)
    {
        const string rider = "player";
        var objects = new Dictionary<string, SniffObjectInfo>(Objects) { ["goal"] = new() { Entry = Goal, ObjectType = UniversalHighGuid.Vehicle, SummonedBy = rider, SummonedByPlayer = true } };
        List<SceneStep> steps = [new() { Kind = SceneStepKind.Despawn, Entry = Goal, Actor = "goal", Time = 9900, Packet = 9900 }];
        List<SniffEvent> events = [new() { Type = SniffEventType.VehicleEnter, Guid = rider, Target = "goal", TimeMs = 100, Packet = 100 },
            new() { Type = SniffEventType.Move, Guid = "goal", TimeMs = 1000, DurationMs = (uint)(arrives - 1000), Packet = 1000 },
            new() { Type = SniffEventType.VehicleExit, Guid = rider, TimeMs = 9500, Packet = 9500 },
            new() { Type = SniffEventType.Despawn, Guid = "goal", TimeMs = 9900, Packet = 9900 }];
        if (castsAt is { } cast)
            events.Insert(2, new SniffEvent { Type = SniffEventType.SpellCast, Guid = "goal", TimeMs = cast, Packet = cast });
        SceneRides.Mark(steps, events, objects);
        Assert.That(steps[0].IsLeftByRider, Is.EqualTo(isLeft));
    }

    [TestCase(1200, 100, 1)]
    [TestCase(2800, 101, 3)]
    [TestCase(1200, 110, null, Description = "at another place")]
    [TestCase(60_000, 100, null, Description = "after its usual time")]
    public void WhoIsThereAgainSoonRespawnsSo(int after, float x, int? seconds)
    {
        var objects = new Dictionary<string, SniffObjectInfo>(Objects) { ["goal"] = new() { Entry = Goal, ObjectType = UniversalHighGuid.Creature, FirstPosition = [100, 0, 0] } };
        List<SceneStep> steps = [new() { Kind = SceneStepKind.Despawn, Entry = Goal, Actor = "goal", Time = 1000, Packet = 1000 }];
        SceneRespawns.Mark(steps, [new() { Type = SniffEventType.Despawn, Guid = "goal", Entry = Goal, TimeMs = 1000, Packet = 1000 },
            new() { Type = SniffEventType.Spawn, Guid = "other", Entry = Goal, Position = [x, 0, 0], TimeMs = 1000 + after, Packet = 1000 + after }], objects);
        Assert.That(steps[0].RespawnSeconds, Is.EqualTo(seconds));
    }

    private static async Task<List<SmartScriptDraft>> Draft(IReadOnlyList<SceneStep> steps)
    {
        var database = DispatchProxy.Create<IDatabaseProvider, SmartScriptDraftWriterTests.EmptyDatabase>();
        var accepted = new SceneTrigger { Kind = SceneTriggerKind.QuestAccept, Id = 28414, Entry = Coach, TimeMs = 0, Description = "" };
        var drafts = await new SmartScriptDraftWriter(database, new NoMcpToolCaller(), new MasterSmartScriptDialect()).Scene(Coach, steps, null, accepted, []);
        return [.. drafts.Select(d => d.Arguments).OfType<SmartScriptDraft>()];
    }
}
