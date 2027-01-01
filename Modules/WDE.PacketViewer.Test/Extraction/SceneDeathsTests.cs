using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.Common.Services.Mcp;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Drafts.Models;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Test.Extraction;

/// <summary>A creature summons a wolf, and goes on when the player has killed it.</summary>
public class SceneDeathsTests
{
    private const uint Girl = 7, Wolf = 8, Quest = 12027;
    private const string GirlActor = "girl", WolfActor = "wolf";
    private const long Dies = 30000;

    private static List<SceneStep> Steps(long goesOn = Dies + 2000) =>
    [
        new() { Kind = SceneStepKind.Emote, Entry = Girl, Actor = GirlActor, Time = 0, Id = 5 },
        new() { Kind = SceneStepKind.Summon, Entry = Girl, Actor = GirlActor, Time = 3000, Id = Wolf, SummonedActor = WolfActor, Position = [10, 0, 0] },
        new() { Kind = SceneStepKind.CompleteQuest, Entry = Girl, Actor = GirlActor, Time = goesOn, Id = Quest, TargetsPlayer = true }
    ];

    private static readonly SniffEvent[] Events =
    [
        new() { Type = SniffEventType.InRange, Guid = GirlActor, Entry = Girl, TimeMs = 0, Position = [0, 0, 0] },
        new() { Type = SniffEventType.Spawn, Guid = WolfActor, Entry = Wolf, TimeMs = 3000, Position = [10, 0, 0] },
        new() { Type = SniffEventType.Death, Guid = WolfActor, Entry = Wolf, TimeMs = Dies }
    ];

    [TestCase(Dies + 2000, true)]
    [TestCase(Dies + 20000, false, Description = "the death can't be the reason")]
    public void TheNextStepWaitsForTheDeath(long goesOn, bool waits)
    {
        var steps = Steps(goesOn);
        SceneDeaths.Mark(steps, Events, 0);
        Assert.That(steps[2].After, Is.EqualTo(waits ? new SceneDeath(Wolf, WolfActor, Dies) : (SceneDeath?)null));
    }

    [TestCase(Dies + 6000, true)]
    [TestCase(Dies - 6000, false, Description = "it goes alive")]
    public void ACorpseGoesOnItsOwn(long goes, bool isLeftOut)
    {
        var steps = Steps();
        steps.Add(new() { Kind = SceneStepKind.Despawn, Entry = Wolf, Actor = WolfActor, Time = goes });
        Assert.That(SceneDeaths.RemoveCorpses(steps, Events, 0).Count, Is.EqualTo(isLeftOut ? 1 : 0));
        Assert.That(steps.Exists(s => s.Kind == SceneStepKind.Despawn), Is.Not.EqualTo(isLeftOut));
    }

    [Test]
    public void ACorpseWhoseDeathStartsTheSceneGoesOnItsOwn()
    {
        const long start = Dies + 50;
        List<SceneStep> steps = [new() { Kind = SceneStepKind.Cast, Entry = Wolf, Actor = WolfActor, Time = 0, Id = 5 }, new() { Kind = SceneStepKind.Despawn, Entry = Wolf, Actor = WolfActor, Time = 5000 }];
        Assert.That(SceneDeaths.RemoveCorpses(steps, Events, start), Has.Count.EqualTo(1));
    }

    [TestCase(Dies + 5000, 1, Description = "nobody tells the guard that the wolf is dead")]
    [TestCase(Dies - 5000, 0)]
    [TestCase(Dies + 50000, 0)]
    public void WhatOthersDoAfterADeathIsQuestioned(long speaks, int notes)
    {
        var steps = Steps();
        steps.Add(new() { Kind = SceneStepKind.Talk, Entry = 9, Actor = "guard", Time = speaks, Text = "We won!" });
        steps = [.. steps.OrderBy(s => s.Time)];
        SceneDeaths.Mark(steps, Events, 0);
        Assert.That(SceneDeaths.DescribeTimed(steps, Events, new HashSet<string> { GirlActor, WolfActor, "guard" }, 0).Count(), Is.EqualTo(notes));
    }

    private const uint Boss = 10;
    private const string BossActor = "boss";

    /// <summary>The boss gives the credit when it dies, and the girl speaks then.</summary>
    private static List<SceneStep> FightWithBoss() =>
    [
        new() { Kind = SceneStepKind.Emote, Entry = Girl, Actor = GirlActor, Time = 0, Id = 5 },
        new() { Kind = SceneStepKind.Talk, Entry = Boss, Actor = BossActor, Time = 4000, Text = "You are weak!" },
        new() { Kind = SceneStepKind.Cast, Entry = Boss, Actor = BossActor, Time = Dies, Id = 73534, TargetsSelf = true },
        new() { Kind = SceneStepKind.Talk, Entry = Girl, Actor = GirlActor, Time = Dies + 3000, Text = "It is over." }
    ];

    private static SniffEvent[] EventsOfBoss(bool fights) =>
    [
        new() { Type = SniffEventType.InRange, Guid = GirlActor, Entry = Girl, TimeMs = 0, Position = [0, 0, 0] },
        new() { Type = SniffEventType.InRange, Guid = BossActor, Entry = Boss, TimeMs = 0, Position = [70, 0, 0] },
        .. fights ? (SniffEvent[])[new() { Type = SniffEventType.CombatEnter, Guid = BossActor, Entry = Boss, TimeMs = 6000 }] : [],
        new() { Type = SniffEventType.Death, Guid = BossActor, Entry = Boss, TimeMs = Dies }
    ];

    [TestCase(true)]
    [TestCase(false, Description = "without a fight it dies always at the same moment")]
    public void OnlyTheEndOfAFightIsAwaited(bool fights)
    {
        var steps = FightWithBoss();
        SceneDeaths.MarkTold(steps, EventsOfBoss(fights), 0);
        var death = new SceneDeath(Boss, BossActor, Dies);
        Assert.That(steps.Select(s => s.Told), Is.EqualTo(fights ? new ToldDeath?[] { null, null, new(death, true, null), new(death, false, 70) } : new ToldDeath?[4]));
    }

    /// <summary>The one whose death the quest wants is no actor, but the others wait for its death.</summary>
    [TestCase(1, true)]
    [TestCase(10, false, Description = "one of many")]
    public async Task WhomTheQuestWantsDeadNeedsNoSteps(int required, bool isAwaited)
    {
        var steps = FightWithBoss();
        steps.RemoveAll(s => s.Actor == BossActor);
        SceneDeaths.MarkTold(steps, [.. EventsOfBoss(true), new() { Type = SniffEventType.QuestKillCredit, Guid = BossActor, Entry = Boss, Id = Boss, TimeMs = Dies, Required = (uint)required }], 0);
        Assert.That(steps[^1].Told != null, Is.EqualTo(isAwaited));
        var database = DispatchProxy.Create<IDatabaseProvider, SmartScriptDraftWriterTests.EmptyDatabase>();
        var drafts = await new SmartScriptDraftWriter(database, new NoMcpToolCaller(), new WrathSmartScriptDialect()).Scene(Girl, steps, null, QuestIsAccepted, []);
        var ofBoss = drafts.Select(d => d.Arguments).OfType<SmartScriptDraft>().Where(d => d.EntryOrGuid == Boss).SelectMany(d => d.Script.Events).Select(e => e.Id);
        Assert.That(ofBoss, Is.EqualTo(isAwaited ? new[] { SmartEventType.Death } : []));
    }

    /// <summary>Not every core has an event for the summoner.</summary>
    [TestCase(true)]
    [TestCase(false)]
    public void TheDeadOneTellsItsSummonerWhenTheCoreDoesNot(bool summonersKnow)
    {
        var steps = FightWithBoss();
        steps.Insert(1, new() { Kind = SceneStepKind.Summon, Entry = Girl, Actor = GirlActor, Time = 1000, Id = Boss, SummonedActor = BossActor, Position = [70, 0, 0] });
        SceneDeaths.Mark(steps, EventsOfBoss(true), 0);
        SceneDeaths.MarkTold(steps, EventsOfBoss(true), 0, summonersKnow);
        Assert.That((steps[^1].After != null, steps[^1].Told != null), Is.EqualTo((summonersKnow, !summonersKnow)));
    }

    [TestCaseSource(nameof(Dialects))]
    public async Task TheDeadOneTellsTheOthers(ISmartScriptDialect dialect)
    {
        var (steps, events) = (FightWithBoss(), EventsOfBoss(true));
        SceneDeaths.MarkTold(steps, events, 0);
        var database = DispatchProxy.Create<IDatabaseProvider, SmartScriptDraftWriterTests.EmptyDatabase>();
        var drafts = await new SmartScriptDraftWriter(database, new NoMcpToolCaller(), dialect).Scene(Girl, steps, null, QuestIsAccepted, []);
        IReadOnlyList<SmartEvent> Of(uint entry) => drafts.Select(d => d.Arguments).OfType<SmartScriptDraft>().Single(d => d.EntryOrGuid == entry).Script.Events;
        var death = Of(Boss).Single(e => e.Id == SmartEventType.Death);
        Assert.That(death.Actions!.Select(a => a.Id), Is.EqualTo(new[] { SmartActionType.Cast, SmartActionType.SetData }));
        Assert.That(Of(Girl).Single(e => e.Id == SmartEventType.DataSet).Params, Is.EqualTo(death.Actions![1].Params));

        var objects = new Dictionary<string, SniffObjectInfo> { [GirlActor] = new() { Guid = GirlActor, Entry = Girl }, [BossActor] = new() { Guid = BossActor, Entry = Boss } };
        var content = new SceneContent(Girl, [Girl, Boss], []) { Places = new ActorPlaces(events, [GirlActor, BossActor], objects, 0) };
        var scenes = await new SmartScriptSceneReader(database, new NoMcpToolCaller(), dialect).Read(new SceneScripts(null, null, ScriptDrafts.Of(drafts)), content);
        Assert.That(scenes.Max(s => SceneVerifier.Verify(s, [], steps, [Girl, Boss], Substitute.For<IDbcSpellService>()).Score), Is.EqualTo(100));
    }

    [Test]
    public void OneOfSeveralIsNoReason()
    {
        var steps = Steps();
        steps.Insert(2, new() { Kind = SceneStepKind.Summon, Entry = Girl, Actor = GirlActor, Time = 3000, Id = Wolf, SummonedActor = "another", Position = [10, 0, 0] });
        SceneDeaths.Mark(steps, Events, 0);
        Assert.That(steps.Any(s => s.After != null), Is.False);
    }

    private static readonly ISmartScriptDialect[] Dialects = [new WrathSmartScriptDialect(), new MasterSmartScriptDialect(), new AzerothSmartScriptDialect(), new CataSmartScriptDialect()];

    [TestCaseSource(nameof(Dialects))]
    public async Task ASmartScriptGoesOnWithTheEvent(ISmartScriptDialect dialect)
    {
        var database = DispatchProxy.Create<IDatabaseProvider, SmartScriptDraftWriterTests.EmptyDatabase>();
        var notes = new List<string>();
        var drafts = await new SmartScriptDraftWriter(database, new NoMcpToolCaller(), dialect).Scene(Girl, Marked(), null, QuestIsAccepted, notes);
        var events = drafts.Select(d => d.Arguments).OfType<SmartScriptDraft>().Single(d => d.EntryOrGuid == Girl).Script.Events;
        Assert.That(events.Any(e => e.Id == SmartEventType.SummonedUnitDies && e.Params[0] == Wolf), Is.EqualTo(dialect.TellsDeathsOfSummons));
        Assert.That(DraftQuestion.In(notes).Any(n => n.Contains("dies")), Is.EqualTo(!dialect.TellsDeathsOfSummons));
        await Confirm(new SmartScriptSceneReader(database, new NoMcpToolCaller(), dialect), drafts);
    }

    /// <summary>The event of the summoner does not know the player who gets the quest.</summary>
    [TestCase(SceneTriggerKind.QuestAccept, EventAiEventType.ReceiveAiEvent)]
    [TestCase(SceneTriggerKind.Spawn, EventAiEventType.SummonedDies)]
    public async Task ADbScriptGoesOnWithTheEvent(SceneTriggerKind trigger, EventAiEventType id)
    {
        var database = DispatchProxy.Create<IDatabaseProvider, SmartScriptDraftWriterTests.EmptyDatabase>();
        var executor = DispatchProxy.Create<IMySqlExecutor, MangosScriptDraftWriterTests.NoRows>();
        var drafts = await new MangosScriptDraftWriter(database, executor, new NoMcpToolCaller()).Scene(Girl, Marked(), null, QuestIsAccepted with { Kind = trigger }, []);
        var events = drafts.Select(d => d.Arguments).OfType<EventAiDraft>().Single(d => d.EntryOrGuid == Girl).Script.Events;
        Assert.That(events.Count(e => e.Id == id), Is.EqualTo(1));
        if (id == EventAiEventType.ReceiveAiEvent)
            await Confirm(new DbScriptSceneReader(database, executor, new NoMcpToolCaller(), []), drafts);
    }

    private static readonly SceneTrigger QuestIsAccepted = new() { Kind = SceneTriggerKind.QuestAccept, Id = Quest, Entry = Girl, TimeMs = 0, Description = "" };

    private static List<SceneStep> Marked()
    {
        var steps = Steps();
        SceneDeaths.Mark(steps, Events, 0);
        return steps;
    }

    private static async Task Confirm(ISniffSceneReader reader, IReadOnlyList<SniffScriptDraft> drafts)
    {
        var objects = new Dictionary<string, SniffObjectInfo> { [GirlActor] = new() { Guid = GirlActor, Entry = Girl }, [WolfActor] = new() { Guid = WolfActor, Entry = Wolf } };
        var content = new SceneContent(Girl, [Girl, Wolf], []) { Places = new ActorPlaces(Events, [GirlActor, WolfActor], objects, 0) };
        var scenes = await reader.Read(new SceneScripts(null, null, ScriptDrafts.Of(drafts)), content);
        var results = scenes.Select(s => SceneVerifier.Verify(s, [], Marked(), [Girl, Wolf], Substitute.For<IDbcSpellService>())).ToList();
        Assert.That(results.Max(r => r.Score), Is.EqualTo(100), string.Join("; ", results.SelectMany(r => r.Steps.Select(s => s.Why).Concat(r.Notes))));
    }
}
