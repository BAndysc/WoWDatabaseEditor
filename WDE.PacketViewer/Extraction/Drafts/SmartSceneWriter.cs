using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction.Drafts.Models;
using WDE.PacketViewer.Mcp.SniffEvents;
using static WDE.PacketViewer.Extraction.Drafts.SmartDrafts;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>Writes a scene as a script per creature: they all start at the same moment, so the pauses count from the start of the scene.</summary>
internal sealed class SmartSceneWriter(uint mainEntry, IReadOnlyList<SceneStep> allSteps, SceneTrigger? trigger, SceneRepeat? repeat,
    IDatabaseProvider database, SmartScriptsInUse inUse, ISmartScriptDialect dialect, List<string> notes)
{
    /// <summary>In points: it does not die.</summary>
    private const int LeastHealth = 1;

    /// <summary>The event of the trigger, null = the creatures and objects have none for it.</summary>
    private readonly SmartEvent? triggerEvent = trigger == null ? null : EventOf(trigger);
    /// <summary>When the summoned actors are there. The others start with the main actor.</summary>
    private readonly Dictionary<(uint Entry, int Number), long> summons = new();
    /// <summary>When the main actor is at the end of a long way and starts the ones which act only then: a fight on the way delays them, too.</summary>
    private readonly Dictionary<(uint Entry, int Number), long> afterWay = new();
    /// <summary>The entries whose creatures all do the same.</summary>
    private readonly HashSet<uint> crowds = SceneCrowds.Find(allSteps, mainEntry);
    private IReadOnlyList<SceneStep> steps = allSteps;
    /// <summary>The first steps after the deaths of others.</summary>
    private List<SceneStep> waitingForDeath = [];

    /// <summary>The main actor has the event of the trigger.</summary>
    private bool IsStartedByTrigger => triggerEvent != null && (trigger!.Kind == SceneTriggerKind.UseItem || trigger.Entry == mainEntry && !trigger.IsGameObject);

    /// <summary>Something else than the main actor gets the event of the trigger, it starts the main actor.</summary>
    private bool IsStartedByAnother => triggerEvent != null && !IsStartedByTrigger && trigger!.Kind != SceneTriggerKind.UseItem &&
                                       (trigger.Entry != null || trigger.Kind == SceneTriggerKind.AreaTrigger);

    public async Task<IReadOnlyList<SniffScriptDraft>> Write()
    {
        foreach (var entry in crowds)
            notes.Add($"The actors {entry} do the same at the same moments: they have one part, and all of them around get it");
        steps = [.. steps.Where(s => s.Number == 1 || !crowds.Contains(s.Entry))];

        // the actors of another scene of these creatures must not start with this one
        var used = new Dictionary<uint, SmartScriptUse>();
        foreach (var entry in steps.Select(s => s.Entry).Append(mainEntry).Distinct())
            used[entry] = await inUse.Of(entry);
        var lastSignal = used.Values.Max(u => u.LastSignal);

        foreach (var step in steps)
            if (step.Kind == SceneStepKind.Summon && step.SummonedNumber != 0)
                summons.TryAdd((step.Id, step.SummonedNumber), step.Time);
        var others = steps.Where(s => s.Entry != mainEntry || s.Number != 1).DistinctBy(s => (s.Entry, s.Number)).OrderBy(s => s.Number).ToList();

        FindStartsAfterWay(others);
        waitingForDeath = [.. steps.Where(s => s.Told is { IsOwn: false })];

        // the one who starts the main actor, when it is an actor of the scene, too
        var starter = IsStartedByAnother && trigger is { IsGameObject: false, Entry: { } triggered } ? others.Find(o => o.Entry == triggered) : null;
        var startsMain = IsStartedByAnother ? triggerEvent! with { Actions = AnswerTo(trigger!, [SetData(mainEntry, lastSignal + 1, yards: starter?.SearchDistance ?? trigger!.SearchDistance)]) } : null;
        var isStartedInScene = starter != null;
        TellStart(lastSignal);
        var summonsMain = trigger?.Summon is { } summon ? SummonBy(summon) : null;

        var scene = new SmartSceneContext(dialect, new SmartScenePaths(database, dialect, notes), others, lastSignal, notes)
        {
            Crowds = crowds, ToldDeaths = [.. waitingForDeath.Select(s => s.Told!.Value.Death).Distinct()], FirstSignalOfDeath = lastSignal + 1 + steps.Max(s => Math.Max(s.Number, s.SummonedNumber))
        };
        var newTexts = new List<CreatureTextRow>();
        var scripts = new List<SniffScriptDraft>();
        var broadcastTexts = await SceneBroadcastTexts.Find(database, steps);
        foreach (var ofEntry in steps.GroupBy(s => s.Entry).OrderBy(g => g.Key != mainEntry))
        {
            var texts = new SmartCreatureTexts(ofEntry.Key, await database.GetCreatureTextsByEntryAsync(ofEntry.Key), used[ofEntry.Key].NextGroup, broadcastTexts, newTexts);
            var events = new List<SmartEvent>();
            if (isStartedInScene && trigger!.Entry == ofEntry.Key)
                events.Add(startsMain!);
            if (summonsMain is { Type: SmartScriptType.Creature } own && own.Entry == ofEntry.Key)
            {
                events.Add(own.Event);
                summonsMain = null;
            }
            // the actors of one entry have one script, each has its own event
            foreach (var actor in ofEntry.GroupBy(s => s.Number).OrderBy(g => g.Key))
                await AddActor(events, scene, texts, ofEntry.Key, actor);
            var isControlled = ofEntry.Any(s => s.WhileControlled);
            if (isControlled)
                notes.Add($"A player steers {ofEntry.Key} in the scene: its events have the flag 'while charmed' ({(int)SmartEventFlags.WhileCharmed}), without it the server stops the script when the player gets on");
            scripts.Add(Draft(ofEntry.Key, events.Select(WithoutNeedlessList).Select(e => isControlled ? e with { Flags = (e.Flags ?? SmartEventFlags.None) | SmartEventFlags.WhileCharmed } : e)));
            await inUse.AddNotes(ofEntry.Key, SmartScriptType.Creature, notes);
        }
        // (who only dies has no steps)
        foreach (var dead in scene.ToldDeaths.Select(d => d.Entry).Distinct().Where(dead => steps.All(s => s.Entry != dead)))
        {
            var events = new List<SmartEvent>();
            TellDeath(events, scene, dead);
            foreach (var tells in events)
                await AddScript(new OwnedEvent(SmartScriptType.Creature, dead, tells));
        }
        if (startsMain != null && !isStartedInScene && ScriptOf(trigger!, startsMain) is { } starts)
            await AddScript(starts);
        if (summonsMain is { } ofCause)
            await AddScript(ofCause);
        if (newTexts.Count > 0)
            scripts.Insert(0, await SmartCreatureTexts.Insert(database, newTexts, notes));
        await AddQuestCopies(scripts);
        return [.. scene.Paths.Drafts, .. scripts];

        async Task AddScript(OwnedEvent owned)
        {
            scripts.Add(Draft(owned.Entry, [WithoutNeedlessList(owned.Event)], owned.Type));
            await inUse.AddNotes(owned.Entry, owned.Type, notes);
        }
    }

    /// <summary>The same scene for the players of other classes and races: their quest has another number.</summary>
    private async Task AddQuestCopies(List<SniffScriptDraft> scripts)
    {
        if ((trigger?.Summon?.Cause ?? trigger) is not { Kind: SceneTriggerKind.QuestAccept or SceneTriggerKind.QuestReward, Id: var quest } cause)
            return;
        var copies = await database.CopiesOf(quest, cause.Kind == SceneTriggerKind.QuestReward, cause.Entry);
        if (copies.Count == 0)
            return;
        var type = EventOf(cause)!.Id;
        for (int i = 0; i < scripts.Count; ++i)
        {
            if (scripts[i].Arguments is not SmartScriptDraft { ScriptType: SmartScriptType.Creature, EntryOrGuid: var entry, Script.Events: var events } ||
                events.FirstOrDefault(e => e.Id == type && e.Params[0] == quest) is not { } first)
                continue;
            var own = first;
            if (SmartTimedList.From(own.Actions ?? []) is { } list)
            {
                var id = await database.FindFreeList((uint)entry, 0);
                scripts.Insert(i, Draft(id, list, SmartScriptType.TimedActionList));
                ++i;
                own = own with { Actions = [Action(SmartActionType.CallTimedActionList, null, [id, (long)SmartActionListTimer.Always])] };
            }
            scripts[i] = Draft((uint)entry, events.SelectMany(e => e == first ? [own, .. copies.Select(copy => own with { Params = [copy] })] : new[] { e }));
            notes.Add($"The quest {quest} exists for other classes or races, too ({string.Join(", ", copies)}): the scene starts with each of them, though the sniff only has {quest}");
        }
    }

    private void FindStartsAfterWay(IReadOnlyList<SceneStep> others)
    {
        List<SceneStep> ofMain = [.. steps.Where(s => s.Entry == mainEntry && s.Number == 1)];
        for (int i = 0; i < ofMain.Count; ++i)
            if (SceneWay.IsLong(ofMain, i, out _) && ofMain[i].Time + ofMain[i].MovesMs - SceneWay.SamePlaceMs is var arrives && ofMain.Find(s => s.Time >= arrives) is { Time: var atEnd })
                foreach (var other in others.Where(o => o.Time >= atEnd))
                    afterWay[(other.Entry, other.Number)] = atEnd;
    }

    /// <summary>When the main actor starts it, null = with its own start.</summary>
    private long? StartOf(SceneStep first) => afterWay.TryGetValue((first.Entry, first.Number), out var atEnd) && !(first.AppearedAt > atEnd) ? atEnd : first.AppearedAt;

    /// <summary>An event with the thing whose script gets it.</summary>
    private readonly record struct OwnedEvent(SmartScriptType Type, uint Entry, SmartEvent Event);

    /// <returns>null = nobody knows what gets the event</returns>
    private static OwnedEvent? ScriptOf(SceneTrigger cause, SmartEvent e) => cause switch
    {
        { Kind: SceneTriggerKind.AreaTrigger } => new OwnedEvent(SmartScriptType.AreaTrigger, cause.Id, e),
        { Entry: { } entry } => new OwnedEvent(cause.IsGameObject ? SmartScriptType.GameObject : SmartScriptType.Creature, entry, e),
        _ => null
    };

    /// <summary>What the player did before lets its owner summon the main actor.</summary>
    private OwnedEvent? SummonBy(SceneSummon summon)
    {
        if (summon.Event is { } sent)
        {
            notes.Add($"No spell summons {mainEntry}: a script has to do it. The spell {summon.Cause.Id} of the item sends the event {sent}, " +
                      (dialect.HasScriptsOfEvents ? "and the draft does it in the script of that event" : "which no SmartScript gets: something else has to summon it"));
            return dialect.HasScriptsOfEvents ? new OwnedEvent(SmartScriptType.Event, sent, new SmartEvent { Id = SmartEventType.EventSent, Actions = SummonAfter(Summon(summon.Step)) }) : null;
        }
        if (EventOf(summon.Cause) is not { } cause)
            return null;
        if (!summon.IsCastOfPlayer)
            notes.Add($"No spell summons {mainEntry}: a script has to do it. The draft does it when {summon.Cause.Description}");
        var brings = summon.IsCastOfPlayer
            ? new SmartAction(SmartActionType.CrossCast, [summon.Step.Id]) { Source = new SmartTarget(SmartTargetType.Invoker), Target = new SmartTarget(SmartTargetType.Invoker) } : Summon(summon.Step);
        return ScriptOf(summon.Cause, cause with { Actions = AnswerTo(summon.Cause, SummonAfter(brings)) });

        List<SmartAction> SummonAfter(SmartAction action) => summon.Step.Time < SceneBuilder.SameMomentMs ? [action] : [BeginList(), Pause(summon.Step.Time), action];
    }

    private void TellStart(long lastSignal)
    {
        var signal = $"'data set {StartData} {lastSignal + 1}'";
        if (trigger != null)
        {
            var hasEvent = IsStartedByTrigger || IsStartedByAnother;
            var before = $"Right before the scene: {trigger.Description}. ";
            notes.Add(hasEvent ? before + "The draft starts with it, check that it is the real trigger" : DraftQuestion.Of($"{before}The draft can't start with it, it starts with {signal}: set it from the real trigger"));
            if ((trigger.Summon?.Cause ?? trigger) is { Quest: { } quest, WhileAura: null } start && EventOf(start)?.Conditions != null)
                notes.Add($"The player gets something for the quest {quest} in the scene: the draft starts only for a player who has it and has not finished it");
            if (trigger is { Kind: SceneTriggerKind.Spawn, Summon: null, IsOfSummon: false, IsOfDatabaseSpawn: false } && hasEvent)
                notes.Add("'Just summoned' is only for summons: a creature with a row in the creature table needs 'on respawn' (11)");
        }
        else if (repeat == null)
            notes.Add(DraftQuestion.Of($"what starts the scene? Nothing in the sniff tells it. The draft starts with {signal}, which nobody sends: set it from the real trigger, or replace the event"));
    }

    private async Task AddActor(List<SmartEvent> events, SmartSceneContext scene, SmartCreatureTexts texts, uint entry, IGrouping<int, SceneStep> actor)
    {
        var isMain = entry == mainEntry && actor.Key == 1;
        // the main actor starts the others, as soon as they are there
        var toStart = new Queue<StartedActor>(isMain ? scene.Others.Where(o => !summons.ContainsKey((o.Entry, o.Number)) && !StartsOnItsOwn(o)).Select(o => new StartedActor(o, StartOf(o))).OrderBy(o => o.At ?? long.MinValue) : []);
        var startsAt = summons.TryGetValue((entry, actor.Key), out var summoned) ? summoned : (StartsOnItsOwn(actor.First()) ? actor.First().AppearedAt : StartOf(actor.First())) ?? -(trigger?.DelayMs ?? 0);
        var isBeaten = isMain && trigger?.Kind == SceneTriggerKind.LowHealth;
        if (isMain && IsStartedByTrigger && trigger is { Kind: SceneTriggerKind.UseItem } && scene.Others.Count == 0 && actor.LastOrDefault() is { Rest: { } rest })
        {
            await AddWorker(events, scene, texts, [.. actor], startsAt, rest);
            return;
        }
        var writer = new SmartActorWriter(scene, texts, PlayerFor(isMain), startsAt, toStart) { IsBeaten = isBeaten, IsStartedByVehicle = isMain && IsStartedByTrigger && trigger is { IsOfVehicle: true } };
        // (it knows its enemies only until the fight ends)
        var actions = await writer.Write([.. actor.OrderBy(s => isBeaten && !IsCreditOfFight(s))]);
        if (isBeaten)
            actions.Insert(1 + actions.Skip(1).TakeWhile(a => a.Source?.Id == SmartTargetType.ThreatList).Count(), Action(SmartActionType.CombatStop, null, default));

        if (isMain && IsStartedByTrigger)
        {
            if (trigger!.Kind == SceneTriggerKind.LowHealth)
            {
                events.Add(new SmartEvent { Id = SmartEventType.Respawn, Actions = [Action(SmartActionType.SetInvincibilityHealth, null, [LeastHealth])] });
                notes.Add(SceneNotes.PreventsDeath);
            }
            if (trigger.Kind == SceneTriggerKind.Death && actor.Any(s => s.Time > SceneBuilder.SameMomentMs))
                notes.Add($"{entry} is dead when the scene starts, and the AI of a dead creature stops: its steps which come later never run. Let another actor or a summoned trigger do them");
            events.Add(triggerEvent! with { Flags = trigger.Kind == SceneTriggerKind.LowHealth ? SmartEventFlags.NotRepeatable : null, Actions = AnswerTo(trigger, actions) });
        }
        else if (isMain && trigger == null && repeat != null)
            events.Add(new SmartEvent { Id = SmartEventType.UpdateOutOfCombat, Params = [repeat.Min, repeat.Max, repeat.Min, repeat.Max], Actions = actions });
        else if (actor.First().StartsWithSummon)
        {
            notes.Add($"{entry} does the same each time when a spell summons it: it starts with its own event, and not with a signal of {mainEntry}");
            events.Add(new SmartEvent { Id = SmartEventType.JustSummoned, Actions = actions });
        }
        else if (actions.Count > 1) // (else it only answers)
            events.Add(new SmartEvent { Id = SmartEventType.DataSet, Params = [StartData, scene.LastSignal + actor.Key], Actions = actions });
        // (the actors of one entry can answer the same)
        events.AddRange(writer.LaterEvents.Where(later => !events.Exists(known => IsSame(known, later))));
        TellDeath(events, scene, entry);
    }

    /// <summary>These events come to a corpse as well, where a list never runs.</summary>
    private static SmartEvent WithoutNeedlessList(SmartEvent e) => e is { Id: SmartEventType.SpellHit or SmartEventType.Death, Actions: { Count: > 1 } actions } && SmartActorWriter.NeedsNoList(actions) ? e with { Actions = [.. actions.Skip(1)] } : e;

    /// <summary>Lets the others go on when this actor is dead.</summary>
    private void TellDeath(List<SmartEvent> events, SmartSceneContext scene, uint entry)
    {
        var signals = waitingForDeath.Where(s => s.Told!.Value.Death.Entry == entry).Select(s => SetData(s.Entry, scene.SignalOf(s.Told!.Value.Death), s.SpawnGuid, s.Told!.Value.SearchDistance)).ToList();
        if (signals.Count == 0)
            return;
        if (events.Find(e => e.Id == SmartEventType.Death) is { Actions: List<SmartAction> known })
            known.AddRange(signals);
        else
            events.Add(new SmartEvent { Id = SmartEventType.Death, Actions = signals });
    }

    private static bool IsSame(SmartEvent one, SmartEvent other) => one.Id == other.Id && one.Params == other.Params && (one.Actions ?? []).SequenceEqual(other.Actions ?? []);

    /// <summary>For the time in which it rests.</summary>
    private const int RestEvent = 1;

    /// <summary>The work begins with the hit, and also on its own after each rest: it has its own event, and both start that one.</summary>
    private async Task AddWorker(List<SmartEvent> events, SmartSceneContext scene, SmartCreatureTexts texts, List<SceneStep> all, long startsAt, SceneRest rest)
    {
        var goes = all.First(s => s is { Kind: SceneStepKind.Move, Goal: not null });
        var work = scene.LastSignal + 1;
        List<SceneStep> answers = [.. all.TakeWhile(s => s != goes), .. all.SkipWhile(s => s != goes).Where(s => s.Kind != SceneStepKind.Move && s.Time == goes.Time)];
        var answer = await new SmartActorWriter(scene, texts, PlayerFor(true), startsAt, []).Write(answers);
        answer.AddRange([new SmartAction(SmartActionType.RemoveTimedEvent, [RestEvent]), Action(SmartActionType.SetRun, null, [goes.Runs ? 1 : 0]), SetDataOfItself(work)]);
        if (SmartActorWriter.NeedsNoList(answer))
            answer.RemoveAt(0);
        events.Add(triggerEvent! with { Actions = answer, Conditions = [.. triggerEvent.Conditions ?? [], SmartCondition.HasAuraItself(rest.Spell).ToJson()] });

        var writer = new SmartActorWriter(scene, texts, PlayerFor(false), goes.Time, []) { Runs = goes.Runs };
        events.Add(new SmartEvent { Id = SmartEventType.DataSet, Params = [StartData, work], Actions = await writer.Write([.. all.Except(answers)]) });
        List<SmartAction> rests = [Action(SmartActionType.Cast, SmartDrafts.Self, [rest.Spell]), new SmartAction(SmartActionType.CreateTimedEvent, [RestEvent, rest.PauseMs, rest.PauseMs])];
        events.AddRange([
            new SmartEvent { Id = SmartEventType.ReachedHome, Actions = rests }, new SmartEvent { Id = SmartEventType.Respawn, Actions = rests },
            new SmartEvent { Id = SmartEventType.TimedEventTriggered, Params = [RestEvent], Actions = [Action(SmartActionType.SetRun, null, [0]), SetDataOfItself(work)] }]);
        notes.Add($"At its own place {mainEntry} rests with the aura {rest.Spell} for {((long)rest.LastsMs).Seconds()}, and when it ends it goes to work again without any hit ({rest.Times} times in the sniff): the draft does the same with a timed event, also after the spawn. " +
                  "The hit only counts while it rests. The number of rounds, and how long each step of the work takes, are the ones of this play: other plays have others");
    }

    /// <summary>Everybody who fights with it gets it at once.</summary>
    private static bool IsCreditOfFight(SceneStep step) => step is { Kind: SceneStepKind.KillCredit or SceneStepKind.CompleteQuest, Time: <= SceneBuilder.SameMomentMs };

    /// <summary>It starts when it is summoned, or with the answer to a hit: nobody has to start it. (With repeated hits it can do more on its own)</summary>
    internal static bool StartsOnItsOwn(SceneStep first) => first.StartsWithSummon || first.Hit is { IsRepeated: false } || first.Told is { IsOwn: false };

    /// <summary>The player who started the scene, not another one who stands closer.</summary>
    private SmartTarget PlayerFor(bool isMain) => trigger switch
    {
        { IsOfVehicle: true } => new SmartTarget(SmartTargetType.ClosestPlayer, [SceneStep.UsualSearch]),
        { Kind: not (SceneTriggerKind.Spawn or SceneTriggerKind.LowHealth) } when isMain && IsStartedByTrigger => new SmartTarget(SmartTargetType.Invoker),
        { Kind: SceneTriggerKind.Spawn, SummonedByPlayer: true } when isMain => new SmartTarget(SmartTargetType.OwnerOrSummoner),
        _ => new SmartTarget(SmartTargetType.ClosestPlayer, [SceneStep.UsualSearch])
    };

    /// <summary>The window of a gossip stays open until a script closes it.</summary>
    /// <param name="cause">what the player did</param>
    /// <param name="actions">of its event</param>
    private static List<SmartAction> AnswerTo(SceneTrigger cause, List<SmartAction> actions)
    {
        if (cause is { Kind: SceneTriggerKind.GossipSelect, ClosesGossip: true })
            actions.Insert(actions[0].Id == SmartActionType.BeginInlineActionList ? 1 : 0, new SmartAction(SmartActionType.CloseGossip, default) { Source = new SmartTarget(SmartTargetType.Invoker) });
        return actions;
    }

    /// <summary>Everybody can go there or wave at the creature.</summary>
    private static IReadOnlyList<JsonElement>? OnlyWithQuest(SceneTrigger trigger) => trigger.Quest is { } quest ? [SmartCondition.HasQuest(quest).ToJson()] : null;

    private static SmartEvent? EventOf(SceneTrigger trigger) => trigger.Kind switch
    {
        SceneTriggerKind.Spawn => new SmartEvent { Id = trigger.IsOfDatabaseSpawn ? SmartEventType.Respawn : SmartEventType.JustSummoned },
        SceneTriggerKind.QuestAccept => new SmartEvent { Id = SmartEventType.AcceptedQuest, Params = [trigger.Id] },
        SceneTriggerKind.QuestReward => new SmartEvent { Id = SmartEventType.RewardQuest, Params = [trigger.Id] },
        SceneTriggerKind.GossipSelect => new SmartEvent { Id = SmartEventType.GossipSelect, Params = [trigger.Id, trigger.Option] },
        SceneTriggerKind.UseGameObject => new SmartEvent { Id = SmartEventType.GossipHello, Params = [0] },
        SceneTriggerKind.SpellClick => new SmartEvent { Id = SmartEventType.SpellClick },
        SceneTriggerKind.TextEmote => new SmartEvent { Id = SmartEventType.ReceiveEmote, Params = [trigger.Id], Conditions = OnlyWithQuest(trigger) },
        SceneTriggerKind.UseItem when trigger.HitsMainActor => new SmartEvent { Id = SmartEventType.SpellHit, Params = [trigger.Id],
            Conditions = trigger.WhileAura is { } aura ? [SmartCondition.HasAuraItself(aura).ToJson()] : null },
        SceneTriggerKind.AreaTrigger => new SmartEvent { Id = SmartEventType.AreaTrigger, Params = [0], Conditions = OnlyWithQuest(trigger) },
        SceneTriggerKind.Death => new SmartEvent { Id = SmartEventType.Death },
        SceneTriggerKind.LowHealth => new SmartEvent { Id = SmartEventType.Health, Params = [0, trigger.HealthPct] },
        _ => null
    };
}
