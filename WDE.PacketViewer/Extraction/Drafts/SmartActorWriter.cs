using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction.Drafts.Models;
using static WDE.PacketViewer.Extraction.Drafts.SmartDrafts;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>What all actors of a scene need of it.</summary>
/// <param name="Dialect">of the core</param>
/// <param name="Paths">which the scene adds</param>
/// <param name="Others">the first step of each actor but the main one</param>
/// <param name="LastSignal">which other scenes use: the actors of this one have the numbers after it</param>
/// <param name="Notes">for who reads the draft</param>
internal sealed record SmartSceneContext(ISmartScriptDialect Dialect, SmartScenePaths Paths, IReadOnlyList<SceneStep> Others, long LastSignal, List<string> Notes)
{
    /// <summary>The entries whose creatures all play one part.</summary>
    public IReadOnlySet<uint> Crowds { get; init; } = new HashSet<uint>();

    /// <summary>For each death which somebody waits for, the first signal is the first number.</summary>
    public List<SceneDeath> ToldDeaths { get; init; } = [];
    /// <summary>The first number which starts no actor.</summary>
    public long FirstSignalOfDeath { get; init; }

    public long SignalOf(SceneDeath death) => FirstSignalOfDeath + ToldDeaths.IndexOf(death);

    /// <summary>They share a script, but each goes its own way.</summary>
    public bool HasSeveral(uint entry) => Others.Any(o => o.Entry == entry && o.Number > 1);
}

/// <param name="First">the first step of the actor</param>
/// <param name="At">in the time of the scene, null = as soon as the scene begins</param>
internal readonly record struct StartedActor(SceneStep First, long? At);

/// <summary>Writes the steps of one actor as an inline action list.</summary>
/// <param name="scene">of the actor</param>
/// <param name="texts">of its entry</param>
/// <param name="starter">the player who takes part in the scene</param>
/// <param name="startsAt">when its list starts</param>
/// <param name="toStart">the actors which it starts, in the order of time</param>
internal sealed class SmartActorWriter(SmartSceneContext scene, SmartCreatureTexts texts, SmartTarget starter, long startsAt, Queue<StartedActor> toStart)
{
    /// <summary>The variable with the player, for the events of the points.</summary>
    private const int StoredPlayer = 1;

    private readonly List<string> notes = scene.Notes;
    private List<SmartAction> actions = [BeginList()];
    private long time = startsAt;
    private int point = 1;
    private bool? runs;

    /// <summary>What it does before the list starts, null = not known.</summary>
    public bool? Runs { init => runs = value; }
    private readonly SmartTarget starter = starter;
    private SmartTarget player = starter;
    /// <summary>The last long way: what comes then starts at its points. Null = there was none.</summary>
    private SceneWay<SmartPathScript>? way;
    private bool isAtEndOfWay, runsOnWay, isInParts;
    /// <summary>When its last move to a thing ends in the sniff. Each spawn has another way, so what it does there waits for the arrival. null = nothing waits.</summary>
    private long? arrives;
    /// <summary>The hit to which the last step was an answer.</summary>
    private SceneHit? answered;

    /// <summary>What it does on its long ways and after deaths, after <see cref="Write(IReadOnlyList{SceneStep})"/>.</summary>
    public List<SmartEvent> LaterEvents { get; } = [];

    /// <summary>The players beat it in a fight: all of them get the credit.</summary>
    public bool IsBeaten { get; init; }

    /// <summary>Something which the player drives started it: a credit for that goes to who sits in it, but nothing else does.</summary>
    public bool IsStartedByVehicle { get; init; }

    private SmartTarget Rewarded => IsBeaten && time <= SceneBuilder.SameMomentMs ? new(SmartTargetType.ThreatList) : IsStartedByVehicle && !isInParts ? new(SmartTargetType.Invoker) : player;

    /// <returns>the actions of the start</returns>
    public async Task<List<SmartAction>> Write(IReadOnlyList<SceneStep> allSteps)
    {
        var first = actions;
        var steps = GoalsLast(allSteps);
        StartOthers(time);
        for (int i = 0; i < steps.Count; ++i)
        {
            var step = steps[i];
            if (step.IsLeftByRider)
            {
                notes.Add(SceneRides.Describe(step));
                continue;
            }
            if (step.After is { } death)
            {
                var canWait = scene.Dialect.TellsDeathsOfSummons && (way == null || isAtEndOfWay || way.IsAtEnd(death.Time));
                notes.Add(SceneDeaths.Describe(death, canWait));
                if (canWait)
                    GoOnAfter(death, new SmartEvent { Id = SmartEventType.SummonedUnitDies, Params = [death.Entry] });
            }
            if (step.Told is { } told)
            {
                var waits = told.IsOwn || way == null || isAtEndOfWay || way.IsAtEnd(told.Death.Time);
                notes.Add(SceneDeaths.Describe(told, step.Entry, waits));
                if (told.IsOwn)
                {
                    await WriteAside(step, new SmartEvent { Id = SmartEventType.Death }, starter.Id == SmartTargetType.ClosestPlayer ? starter : new(SmartTargetType.Stored, [StoredPlayer]));
                    continue;
                }
                if (waits)
                    GoOnAfter(told.Death, new SmartEvent { Id = SmartEventType.DataSet, Params = [StartData, scene.SignalOf(told.Death)] });
            }
            if (step.Hit is { } hit)
            {
                if (hit != answered && !hit.IsKnown)
                    notes.Add(SceneAnswers.Describe(hit, step.Entry, true));
                if (hit.IsRepeated || way != null && !isAtEndOfWay && !way.IsAtEnd(hit.Time))
                {
                    if (!hit.IsKnown)
                        await WriteAside(step, new SmartEvent { Id = SmartEventType.SpellHit, Params = [hit.Spell] }, PlayerOf(hit));
                    continue;
                }
                if (hit != answered)
                    GoOnAfter(hit);
                answered = hit;
            }
            if (way != null && !isAtEndOfWay && step.Time > time + SceneWay.SamePlaceMs)
                GoOnAtPoint(way, step.Time);
            StartOthers(step.Time);
            WaitUntil(step.Time);
            if ((way == null || isAtEndOfWay) && !scene.HasSeveral(step.Entry) && SceneWay.IsLong(steps, i, out var route))
                await GoLongWay(step, route);
            else
                await Write(step);
        }
        StartOthers(long.MaxValue);
        FinishWay();
        notes.AddRange(SceneAnswers.QuestionsOfRepeated(steps));
        foreach (var answer in LaterEvents)
            if (answer is { Id: SmartEventType.SpellHit, Actions: List<SmartAction> atOnce } && NeedsNoList(atOnce))
                atOnce.RemoveAt(0);
        if (LaterEvents.SelectMany(e => e.Actions ?? []).Any(a => a.Source?.Id == SmartTargetType.Stored || a.Target?.Id == SmartTargetType.Stored))
            first.Insert(1, Action(SmartActionType.StoreTarget, starter, [StoredPlayer]));
        return first;
    }

    /// <summary>What it does when it leaves comes before the move: only right after that one a script can wait for the arrival.</summary>
    private static List<SceneStep> GoalsLast(IReadOnlyList<SceneStep> steps)
    {
        List<SceneStep> ordered = [.. steps];
        for (int i = ordered.Count - 2; i >= 0; --i)
            for (int j = i; j + 1 < ordered.Count && ordered[j].Goal != null && ordered[j].Kind == SceneStepKind.Move && ordered[j + 1].Kind != SceneStepKind.Move && ordered[j + 1].Time == ordered[j].Time; ++j)
                (ordered[j], ordered[j + 1]) = (ordered[j + 1], ordered[j]);
        return ordered;
    }

    private async Task GoLongWay(SceneStep step, SceneRoute route)
    {
        FinishWay();
        if (step.Route != null || !scene.Dialect.HasPathSpeeds)
            await SetSpeed(step);
        (way, runsOnWay, runs, isAtEndOfWay) = (await scene.Paths.LongWayOf(step, route), step.Runs, step.Runs, false);
        actions.Add(scene.Dialect.StartPath((uint)way.Path, step.Runs) with { Source = Self });
    }

    /// <summary>The next point has an event of its own.</summary>
    private void GoOnAtPoint(SceneWay<SmartPathScript> on, long moment)
    {
        StartPart();
        (time, isAtEndOfWay) = (on.StartAt(moment, new SmartPathScript(actions)), on.IsAtEnd(moment));
    }

    /// <summary>The fight takes another time in each play.</summary>
    private void GoOnAfter(SceneDeath death, SmartEvent told)
    {
        StartPart();
        LaterEvents.Add(told with { Actions = actions });
        (time, isAtEndOfWay) = (death.Time, true);
    }

    private void GoOnAfter(SceneHit hit)
    {
        StartPart();
        player = PlayerOf(hit);
        LaterEvents.Add(new SmartEvent { Id = SmartEventType.SpellHit, Params = [hit.Spell], Actions = actions });
        (time, isAtEndOfWay) = (hit.Time, true);
    }

    /// <summary>The answer to a hit or to its death comes at once, and what the actor does otherwise goes on.</summary>
    private async Task WriteAside(SceneStep step, SmartEvent answers, SmartTarget ofEvent)
    {
        var (own, ofPlayer) = (actions, player);
        if (LaterEvents.Find(e => e.Id == answers.Id && e.Params == answers.Params) is { Actions: List<SmartAction> same })
            actions = same;
        else
            LaterEvents.Add(answers with { Actions = actions = [] });
        player = ofEvent;
        await Write(step);
        (actions, player) = (own, ofPlayer);
    }

    /// <summary>The invoker is the vehicle when the player drives one, and it hears no whispers: the first event has to remember the player when it knows them.</summary>
    private SmartTarget PlayerOf(SceneHit hit) => hit.IsByVehicle && starter.Id != SmartTargetType.ClosestPlayer ? new(SmartTargetType.Stored, [StoredPlayer]) : new(SmartTargetType.Invoker);

    /// <summary>A list which only does things at once: without it, they are also done while another list runs, and by a dead creature: its lists stand still.</summary>
    public static bool NeedsNoList(IReadOnlyList<SmartAction> actions) => actions is [{ Id: SmartActionType.BeginInlineActionList }, ..] && actions.All(a => a.Id is not (SmartActionType.After or SmartActionType.AfterMovement));

    /// <summary>What comes now is of another event. Nobody made that one happen, so the first event has to remember its player.</summary>
    private void StartPart()
    {
        (actions, isInParts) = ([BeginList()], true);
        if (starter.Id != SmartTargetType.ClosestPlayer)
            player = new SmartTarget(SmartTargetType.Stored, [StoredPlayer]);
    }

    private void FinishWay()
    {
        if (way != null)
            LaterEvents.AddRange(scene.Paths.Finish(way, runsOnWay));
    }

    private void WaitUntil(long moment)
    {
        if (arrives is { } arrival && moment > time)
        {
            arrives = null;
            if (moment >= arrival - SceneWay.SamePlaceMs && actions[^1].Id == SmartActionType.MoveToPosition)
            {
                actions.Add(Meta(SmartActionType.AfterMovement, default));
                if (TimeRounding.Pause(moment - arrival) is > 0 and var stays)
                    actions.Add(Pause(stays));
                time = moment;
                return;
            }
        }
        if ((!isInParts ? moment - time : TimeRounding.Pause(moment - time)) is > 0 and var pause)
            actions.Add(Pause(pause));
        time = Math.Max(time, moment);
    }

    private void StartOthers(long until)
    {
        while (toStart.TryPeek(out var next) && (next.At ?? long.MinValue) <= until)
        {
            var other = toStart.Dequeue().First;
            if (next.At is { } at)
                WaitUntil(at);
            actions.Add(scene.Crowds.Contains(other.Entry) ? SetDataOfAll(other.Entry, scene.LastSignal + other.Number, other.SearchDistance)
                : SetData(other.Entry, scene.LastSignal + other.Number, other.SpawnGuid, other.SearchDistance));
        }
    }

    // ---- one step ----------------------------------------------------------------------------------

    /// <summary>It walks or runs with a speed which the script set, null = with its usual one.</summary>
    private (bool Runs, float Speed)? changedSpeed;

    private async Task SetSpeed(SceneStep move)
    {
        var speed = await scene.Paths.SpeedOf(move);
        if (speed.Own is { } own)
        {
            if (changedSpeed == (move.Runs, own))
                return;
            actions.Add(scene.Dialect.SetSpeed(move.Runs, own) with { Source = Self });
            changedSpeed = (move.Runs, own);
            notes.Add($"{move.Entry} goes {own:0.#} yd/s (packet {move.Packet}), and usually {speed.Usual:0.#} yd/s: the draft sets the speed. When it always moves like this, correct creature_template instead");
        }
        else if (changedSpeed is { } changed && changed.Runs == move.Runs)
        {
            actions.Add(scene.Dialect.SetSpeed(move.Runs, speed.Usual) with { Source = Self });
            changedSpeed = null;
        }
    }

    private void Add(SmartActionType id, ScriptParameters parameters) => actions.Add(Action(id, null, parameters));

    private void Add(SmartActionType id, SmartTarget target, ScriptParameters parameters) => actions.Add(Action(id, target, parameters));

    private async Task Write(SceneStep step)
    {
        switch (step.Kind)
        {
            case SceneStepKind.Talk:
                Talk(step);
                break;
            case SceneStepKind.Emote when step.OtherEmotes.Count > 0:
                Add(SmartActionType.RandomEmote, [.. step.OtherEmotes.Prepend(step.Id).Take(SmartDrafts.MaxRandomEmotes)]);
                break;
            case SceneStepKind.Emote:
                Add(SmartActionType.Emote, [step.Id]);
                break;
            case SceneStepKind.Sound:
                Add(SmartActionType.Sound, [step.Id]);
                break;
            case SceneStepKind.Cast:
                Add(SmartActionType.Cast, step.TargetsPlayer ? player : step.TargetsSelf ? Self
                    : step.TargetEntry is { } target ? Closest(target, step.TargetSearchDistance)
                    : new SmartTarget(SmartTargetType.Victim), [step.Id]); // (the pet of a player)
                break;
            case SceneStepKind.PlayerCast:
                actions.Add(new SmartAction(SmartActionType.CrossCast, [step.Id]) { Source = player, Target = player });
                break;
            case SceneStepKind.Move when step.Route is { } route:
                await SetSpeed(step);
                actions.Add(scene.Dialect.StartPath(await scene.Paths.Of(step, route), step.Runs) with { Source = Self });
                runs = step.Runs;
                break;
            case SceneStepKind.Move when step.Position is { } p:
                if (runs != step.Runs)
                    Add(SmartActionType.SetRun, [step.Runs ? 1 : 0]);
                runs = step.Runs;
                await SetSpeed(step);
                if (step is { NeedsNoPlace: true, Relative: { } relative })
                {
                    var walk = scene.Dialect.Go(relative);
                    actions.Add(walk with { Source = walk.Source ?? Self });
                    break;
                }
                if (step.ToHome)
                {
                    GoHome(step);
                    break;
                }
                if (step.Goal != null || step.WaitsForArrival)
                    arrives = step.Time + step.MovesMs;
                if (step.Goal is { IsOnePlace: false } goal)
                    Add(SmartActionType.MoveToPosition, Closest(goal.Target, goal.SearchDistance), [point++, 0, 0, goal.Yards is { } yards ? scene.Dialect.ContactDistance(yards) : 1]);
                else if (step.ToPlayer)
                    Add(SmartActionType.MoveToPosition, player, [point++]);
                else
                    Add(SmartActionType.MoveToPosition, SmartTarget.At(p[0], p[1], p[2], step.Orientation ?? 0), step.OnTransport ? [point++, 1] : [point++]);
                break;
            case SceneStepKind.Jump when step.Position is { } p:
                actions.Add(scene.Dialect.JumpTo(p, step.Jump ?? JumpSpeed.Default));
                break;
            case SceneStepKind.Teleport when step.Position is { } p:
                actions.Add(new SmartAction(SmartActionType.Teleport, [step.Id]) { Source = Self with { X = p[0], Y = p[1], Z = p[2], O = step.Orientation ?? 0 } });
                break;
            case SceneStepKind.Turn when step.TargetsPlayer:
                Add(SmartActionType.SetOrientation, player, default);
                break;
            case SceneStepKind.Turn when step.Goal is { } thing:
                Add(SmartActionType.SetOrientation, Closest(thing.Target, SceneStep.UsualSearch), default);
                break;
            case SceneStepKind.Turn when step is { TargetEntry: { } faced, TargetsSelf: false }:
                Add(SmartActionType.SetOrientation, Closest(faced, step.TargetSearchDistance), default);
                break;
            case SceneStepKind.Turn when step.Orientation is { } facing:
                Add(SmartActionType.SetOrientation, SmartTarget.At(0, 0, 0, facing), default);
                break;
            case SceneStepKind.StandState:
                foreach (var change in SmartDrafts.StandState(step.Id, step.Previous))
                    Add(change.Id, change.Params);
                break;
            case SceneStepKind.EmoteState:
                Add(SmartActionType.SetEmoteState, [step.Id]);
                break;
            case SceneStepKind.AnimKit or SceneStepKind.AnimKitState when scene.Dialect.HasAnimKits:
                Add(SmartActionType.PlayAnimKit, [step.Id, (long)(step.Kind == SceneStepKind.AnimKit ? SmartAnimKitType.OneShot : SmartAnimKitType.Ai)]);
                break;
            case SceneStepKind.AnimKit or SceneStepKind.AnimKitState:
                notes.Add(SceneNotes.NoAnimKit(step));
                break;
            case SceneStepKind.AddNpcFlags or SceneStepKind.RemoveNpcFlags:
                Add(step.Kind == SceneStepKind.AddNpcFlags ? SmartActionType.AddNpcFlags : SmartActionType.RemoveNpcFlags, [step.Id]);
                break;
            case SceneStepKind.AddUnitFlags or SceneStepKind.RemoveUnitFlags:
                var changes = scene.Dialect.ChangeUnitFlags((GameDefines.UnitFlags)step.Id, step.Kind == SceneStepKind.AddUnitFlags);
                actions.AddRange(changes.Select(action => action with { Source = Self }));
                if (changes.Count == 0)
                    notes.Add(SceneNotes.NoUnitFlags(step));
                break;
            case SceneStepKind.Faction:
                Add(SmartActionType.SetFaction, [step.Id]);
                break;
            case SceneStepKind.Follow:
                Add(SmartActionType.Follow, new SmartTarget(SmartTargetType.OwnerOrSummoner), default);
                break;
            case SceneStepKind.UpdateTemplate:
                Add(SmartActionType.UpdateTemplate, [step.Id]);
                break;
            case SceneStepKind.KillCredit:
                // the editor writes the one who gets it as the source
                actions.Add(new SmartAction(SmartActionType.CallKilledMonster, [step.Id]) { Source = Rewarded });
                break;
            case SceneStepKind.CompleteQuest:
                actions.Add(new SmartAction(SmartActionType.CallEventHappens, [step.Id]) { Source = Rewarded });
                break;
            case SceneStepKind.Summon when step.Position != null:
                actions.Add(Summon(step));
                if (scene.Others.FirstOrDefault(o => o.Entry == step.Id && o.Number == step.SummonedNumber) is { } appeared && !SmartSceneWriter.StartsOnItsOwn(appeared))
                    actions.Add(SetData(step.Id, scene.LastSignal + step.SummonedNumber, yards: appeared.SearchDistance));
                break;
            case SceneStepKind.Equip when step.Equipment is { } held:
                Add(SmartActionType.Equip, [0, 0, held.MainHand, held.OffHand, held.Ranged]);
                break;
            case SceneStepKind.SummonObject:
                actions.Add(SummonObject(step));
                break;
            case SceneStepKind.RemoveAura:
                Add(SmartActionType.RemoveAura, [step.Id]);
                break;
            case SceneStepKind.Active:
                Add(SmartActionType.SetActive, [step.Id]);
                break;
            case SceneStepKind.Attack:
                Add(SmartActionType.AttackStart, step.TargetEntry is { } enemy ? Closest(enemy, step.TargetSearchDistance) : player, default);
                break;
            case SceneStepKind.Despawn:
                if (step.RespawnSeconds != null)
                    notes.Add(SceneRespawns.Describe(step));
                Add(SmartActionType.Despawn, [0, step.RespawnSeconds ?? 0]);
                break;
            default:
                notes.Add(SceneNotes.NotWritten(step));
                break;
        }
    }

    /// <summary>The core knows the place of each spawn: when it is there, an event goes on.</summary>
    private void GoHome(SceneStep step)
    {
        Add(SmartActionType.Evade, default);
        if (!step.Runs)
            notes.Add($"{step.Entry} goes back to its own place (packet {step.Packet}): the draft lets it evade, that brings each spawn home. It walks in the sniff, with an evade it runs");
        StartPart();
        LaterEvents.Add(new SmartEvent { Id = SmartEventType.ReachedHome, Actions = actions });
        (time, isAtEndOfWay) = (step.Time + step.MovesMs, true);
    }

    private void Talk(SceneStep step)
    {
        var group = texts.GroupOf(step, out var known);
        if (texts.OtherGroupsOf(step, group) is { Count: > 0 } apart)
            notes.Add($"creature_text {step.Entry} has lines, one of which is said at random, in groups of their own: {string.Join(", ", apart)}. One action can only say a random line of one group, " +
                      $"so the draft adds them to the group {group}. Delete the other rows afterwards when no script uses their groups");
        // (the player of the event hears it anyway. In an event of another creature that one would be named)
        if (player.Id != SmartTargetType.Invoker && (SceneText.HasPlayerVariable(step.Text ?? "") || step.Others.Any(line => SceneText.HasPlayerVariable(line.Text))))
            actions.Add(new SmartAction(SmartActionType.Talk, [group, 0, 1]) { Source = player }); // (the editor writes the listener as the source)
        else
            Add(SmartActionType.Talk, [group]);
        // a new text gets the emote and the voice with it
        if (known == null)
            return;
        if (step.Id != 0 && known.Emote == 0)
            Add(SmartActionType.Emote, [step.Id]);
        if (step.Voice == 0 || step.Voice == known.Sound)
            return;
        if (known.Sound != 0)
            notes.Add($"creature_text {step.Entry} group {group} has the sound {known.Sound}, its voice in the sniff is {step.Voice} (packet {step.Packet})");
        // the broadcast text can have it: the core would play it twice
        else if (known.BroadcastTextId == 0)
            Add(SmartActionType.Sound, [step.Voice]);
        else
            notes.Add($"creature_text {step.Entry} group {group} has no sound, its voice is {step.Voice}");
    }
}
