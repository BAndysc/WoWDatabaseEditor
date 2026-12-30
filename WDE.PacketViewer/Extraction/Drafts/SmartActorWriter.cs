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

    /// <summary>They share a script, but each goes its own way.</summary>
    public bool HasSeveral(uint entry) => Others.Any(o => o.Entry == entry && o.Number > 1);
}

/// <summary>Writes the steps of one actor as an inline action list.</summary>
/// <param name="scene">of the actor</param>
/// <param name="texts">of its entry</param>
/// <param name="starter">the player who takes part in the scene</param>
/// <param name="startsAt">when its list starts</param>
/// <param name="toStart">the actors which it starts, as soon as they are there</param>
internal sealed class SmartActorWriter(SmartSceneContext scene, SmartCreatureTexts texts, SmartTarget starter, long startsAt, Queue<SceneStep> toStart)
{
    /// <summary>The variable with the player, for the events of the points.</summary>
    private const int StoredPlayer = 1;

    private readonly List<string> notes = scene.Notes;
    private List<SmartAction> actions = [BeginList()];
    private long time = startsAt;
    private int point = 1;
    private bool? runs;
    private readonly SmartTarget starter = starter;
    private SmartTarget player = starter;
    /// <summary>The last long way: what comes then starts at its points. Null = there was none.</summary>
    private SceneWay<SmartPathScript>? way;
    private bool isAtEndOfWay, runsOnWay, isInParts;
    /// <summary>The hit to which the last step was an answer.</summary>
    private SceneHit? answered;

    /// <summary>What it does on its long ways and after deaths, after <see cref="Write(IReadOnlyList{SceneStep})"/>.</summary>
    public List<SmartEvent> LaterEvents { get; } = [];

    /// <summary>The players beat it in a fight: all of them get the credit.</summary>
    public bool IsBeaten { get; init; }

    private SmartTarget Rewarded => IsBeaten && time <= SceneBuilder.SameMomentMs ? new(SmartTargetType.ThreatList) : player;

    /// <returns>the actions of the start</returns>
    public async Task<List<SmartAction>> Write(IReadOnlyList<SceneStep> steps)
    {
        var first = actions;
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
                    GoOnAfter(death);
            }
            if (step.Hit is { } hit)
            {
                if (hit != answered && !hit.IsKnown)
                    notes.Add(SceneAnswers.Describe(hit, step.Entry, true));
                if (hit.IsRepeated || way != null && !isAtEndOfWay && !way.IsAtEnd(hit.Time))
                {
                    if (!hit.IsKnown)
                        await WriteAside(step, hit);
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
        foreach (var answer in LaterEvents)
            if (answer is { Id: SmartEventType.SpellHit, Actions: List<SmartAction> atOnce } && NeedsNoList(atOnce))
                atOnce.RemoveAt(0);
        if (LaterEvents.SelectMany(e => e.Actions ?? []).Any(a => a.Source?.Id == SmartTargetType.Stored || a.Target?.Id == SmartTargetType.Stored))
            first.Insert(1, Action(SmartActionType.StoreTarget, starter, [StoredPlayer]));
        return first;
    }

    private async Task GoLongWay(SceneStep step, SceneRoute route)
    {
        FinishWay();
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
    private void GoOnAfter(SceneDeath death)
    {
        StartPart();
        LaterEvents.Add(new SmartEvent { Id = SmartEventType.SummonedUnitDies, Params = [death.Entry], Actions = actions });
        (time, isAtEndOfWay) = (death.Time, true);
    }

    private void GoOnAfter(SceneHit hit)
    {
        StartPart();
        player = PlayerOf(hit);
        LaterEvents.Add(new SmartEvent { Id = SmartEventType.SpellHit, Params = [hit.Spell], Actions = actions });
        (time, isAtEndOfWay) = (hit.Time, true);
    }

    /// <summary>The answer to a hit comes at once, and what the actor does otherwise goes on.</summary>
    private async Task WriteAside(SceneStep step, SceneHit hit)
    {
        var (own, ofPlayer) = (actions, player);
        if (LaterEvents.Find(e => e.Id == SmartEventType.SpellHit && e.Params[0] == hit.Spell) is { Actions: List<SmartAction> same })
            actions = same;
        else
            LaterEvents.Add(new SmartEvent { Id = SmartEventType.SpellHit, Params = [hit.Spell], Actions = actions = [] });
        player = PlayerOf(hit);
        await Write(step);
        (actions, player) = (own, ofPlayer);
    }

    /// <summary>The invoker is the vehicle when the player drives one, and it hears no whispers: the first event has to remember the player when it knows them.</summary>
    private SmartTarget PlayerOf(SceneHit hit) => hit.IsByVehicle && starter.Id != SmartTargetType.ClosestPlayer ? new(SmartTargetType.Stored, [StoredPlayer]) : new(SmartTargetType.Invoker);

    /// <summary>A list which only does things at once: without it, they are also done while another list runs.</summary>
    public static bool NeedsNoList(IReadOnlyList<SmartAction> actions) => actions is [{ Id: SmartActionType.BeginInlineActionList }, ..] && actions.All(a => a.Id != SmartActionType.After);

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
        if ((!isInParts ? moment - time : TimeRounding.Pause(moment - time)) is > 0 and var pause)
            actions.Add(Pause(pause));
        time = Math.Max(time, moment);
    }

    private void StartOthers(long until)
    {
        while (toStart.TryPeek(out var other) && (other.AppearedAt ?? long.MinValue) <= until)
        {
            toStart.Dequeue();
            if (other.AppearedAt is { } appears)
                WaitUntil(appears);
            actions.Add(scene.Crowds.Contains(other.Entry) ? SetDataOfAll(other.Entry, scene.LastSignal + other.Number, other.SearchDistance)
                : SetData(other.Entry, scene.LastSignal + other.Number, other.SpawnGuid, other.SearchDistance));
        }
    }

    // ---- one step ----------------------------------------------------------------------------------

    private void Add(SmartActionType id, ScriptParameters parameters) => actions.Add(Action(id, null, parameters));

    private void Add(SmartActionType id, SmartTarget target, ScriptParameters parameters) => actions.Add(Action(id, target, parameters));

    private async Task Write(SceneStep step)
    {
        switch (step.Kind)
        {
            case SceneStepKind.Talk:
                Talk(step);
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
                actions.Add(scene.Dialect.StartPath(await scene.Paths.Of(step, route), step.Runs) with { Source = Self });
                runs = step.Runs;
                break;
            case SceneStepKind.Move when step.Position is { } p:
                if (runs != step.Runs)
                    Add(SmartActionType.SetRun, [step.Runs ? 1 : 0]);
                runs = step.Runs;
                if (step is { NeedsNoPlace: true, Relative: { } relative })
                {
                    var walk = scene.Dialect.Go(relative);
                    actions.Add(walk with { Source = walk.Source ?? Self });
                    break;
                }
                if (step.ToPlayer)
                    Add(SmartActionType.MoveToPosition, player, [point++]);
                else
                    Add(SmartActionType.MoveToPosition, SmartTarget.At(p[0], p[1], p[2], step.Orientation ?? 0), [point++]);
                break;
            case SceneStepKind.Jump when step.Position is { } p:
                actions.Add(scene.Dialect.JumpTo(p, step.Jump ?? JumpSpeed.Default));
                break;
            case SceneStepKind.Turn when step.TargetsPlayer:
                Add(SmartActionType.SetOrientation, player, default);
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
            case SceneStepKind.KillCredit:
                // the editor writes the one who gets it as the source
                actions.Add(new SmartAction(SmartActionType.CallKilledMonster, [step.Id]) { Source = Rewarded });
                break;
            case SceneStepKind.CompleteQuest:
                actions.Add(new SmartAction(SmartActionType.CallEventHappens, [step.Id]) { Source = Rewarded });
                break;
            case SceneStepKind.Summon when step.Position != null:
                actions.Add(Summon(step));
                if (scene.Others.FirstOrDefault(o => o.Entry == step.Id && o.Number == step.SummonedNumber) is { } appeared)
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
                Add(SmartActionType.AttackStart, player, default);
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

    private void Talk(SceneStep step)
    {
        var group = texts.GroupOf(step, out var known);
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
