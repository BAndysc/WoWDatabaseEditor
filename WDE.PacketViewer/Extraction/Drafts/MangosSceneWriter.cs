using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.PacketViewer.Extraction.Drafts.Models;
using WDE.PacketViewer.Extraction.Verification;
using WDE.QueryGenerators.Base;
using static WDE.PacketViewer.Extraction.Drafts.MangosDrafts;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>Writes the steps of a scene as a relay. When its source leaves before the end, the rest is a relay of another actor.</summary>
internal sealed class MangosSceneWriter(uint mainEntry, SceneTrigger? trigger, MangosLines lines, MangosFreeIds freeIds, List<string> notes)
{
    /// <summary>One of the actors: several can have the same entry.</summary>
    private readonly record struct Actor(uint Entry, int Number)
    {
        public static Actor Of(SceneStep step) => new(step.Entry, step.Number);
    }

    /// <summary>Who does a step, and on whom.</summary>
    private readonly record struct Roles(DbScriptObject Source, DbScriptObject Target, DbScriptBuddy? Buddy)
    {
        /// <summary>The actor is not the source of the script.</summary>
        public bool IsByBuddy => Source == DbScriptObject.Buddy;
    }

    /// <summary>A script which the player did not start has no player.</summary>
    private readonly bool hasPlayer = trigger is { Kind: not SceneTriggerKind.Spawn } or { SummonedByPlayer: true } || SummonOf(trigger) != null;
    /// <summary>The custom AI event D, as far as the authors of the database send it.</summary>
    private const int DeathSignal = 9, DeathSignalYards = 200;

    private readonly Dictionary<Actor, bool> runs = new();
    /// <summary>Creatures can go the same way together.</summary>
    private readonly List<(SceneRoute Route, long Path)> routes = new();
    private readonly List<SniffScriptDraft> paths = new(), scripts = new();
    /// <summary>The last long way: what comes then is in the scripts of its points. Null = there was none.</summary>
    private SceneWay<long>? way;
    private bool isAtEndOfWay;
    /// <summary>All long ways: which points have scripts is only known at the end.</summary>
    private readonly List<SceneWay<long>> ways = [];
    private List<DbScriptRow> rows = new();
    /// <summary>The entries of which several objects appear.</summary>
    private HashSet<uint> objectsOf = [];
    /// <summary>Who the relay belongs to.</summary>
    private Actor leader = new(mainEntry, 1);
    private long time = -(trigger?.DelayMs ?? 0);
    private DbScriptReference current = new(DbScriptTable.Relay, 0);
    /// <summary>The player is the source of the script, and the leader its target.</summary>
    private bool isReversed = trigger?.IsPlayerTheSource(mainEntry) == true;
    /// <summary>What starts the scripts after the first one.</summary>
    private readonly List<(uint Entry, EventAiEvent Event)> events = [];
    /// <summary>These start a script.</summary>
    private readonly HashSet<SceneDeath> awaited = [];
    private long newestRelay, newestOfWay, lastPath;

    /// <summary>Where the first script is. The ones which it starts are relays.</summary>
    public DbScriptTable Table { get; init; } = DbScriptTable.Relay;

    /// <param name="steps">of the scene</param>
    /// <param name="relay">the id of the first script</param>
    public async Task<IReadOnlyList<SniffScriptDraft>> Write(IReadOnlyList<SceneStep> steps, long relay)
    {
        current = new DbScriptReference(Table, relay);
        objectsOf = steps.Where(s => s.Kind == SceneStepKind.SummonObject).GroupBy(s => s.Id).Where(same => same.Skip(1).Any()).Select(same => same.Key).ToHashSet();
        newestRelay = Table == DbScriptTable.Relay ? relay : -1;
        for (int i = 0; i < steps.Count; ++i)
        {
            var step = steps[i];
            if (DeathBefore(steps, i) is { } death)
                await GoOnAfter(death, needsPlayer: hasPlayer && steps.Skip(i).Any(s => s.TargetsPlayer));
            if (step.After is { } ofStep)
                notes.Add(SceneDeaths.Describe(ofStep, awaited.Contains(ofStep)));
            if (step.Hit is { IsKnown: false } hit && (i == 0 || steps[i - 1].Hit != step.Hit))
                notes.Add(SceneAnswers.Describe(hit, step.Entry, false));
            if (IsAtNextPoint(step))
                await GoOnAtPoint(way!, step.Time);
            var pause = way == null && events.Count == 0 ? step.Time - time : TimeRounding.Pause(step.Time - time);
            if (pause > 0)
                rows.Add(DbScriptRow.Wait(pause));
            time = step.Time;
            if (step.Kind == SceneStepKind.Despawn && Actor.Of(step) == leader && FindSuccessor(steps, i) is { } next)
                await GoOnWith(next, step.Time);
            else if (GoesToThing(step) && WaitsForArrival(steps, i))
                await GoOnAtThing(step);
            else if (CanGoLongWay(step) && SceneWay.IsLong(steps, i, out var route))
                await GoLongWay(step, route);
            else
                await Write(step, RolesOf(step));
        }
        FinishScript();
        NoteMissingObjects(steps);
        return [.. paths, .. ways.Select(w => DraftPath(w.Path, w.Route.Points, w.Scripts)), .. scripts, .. events.GroupBy(e => e.Entry, e => e.Event).Select(e => EventAi(e.Key, [.. e]))];
    }

    /// <summary>The relay of an event has who made it happen as its source, and the creature as its target.</summary>
    private void FinishScript()
    {
        JoinWaits(rows);
        scripts.Add(DbScript(current.Type, current.Id, isReversed ? [.. rows.Select(row => row.Reversed())] : rows));
        isReversed = false;
    }

    /// <summary>A step between them was left out, or one after the last.</summary>
    private static void JoinWaits(List<DbScriptRow> rows)
    {
        for (int i = rows.Count - 1; i > 0; --i)
            if (rows[i] is { Kind: DbScriptRowKind.Wait } wait && rows[i - 1] is { Kind: DbScriptRowKind.Wait } before)
            {
                rows[i - 1] = DbScriptRow.Wait((before.Milliseconds ?? 0) + (wait.Milliseconds ?? 0));
                rows.RemoveAt(i);
            }
        if (rows is [.., { Kind: DbScriptRowKind.Wait }])
            rows.RemoveAt(rows.Count - 1);
    }

    // ---- one step ----------------------------------------------------------------------------------

    /// <summary>A step can have one buddy: the actor when it is not the source, else the target.</summary>
    private Roles RolesOf(SceneStep step)
    {
        if (GoesToThing(step))
            return new Roles(DbScriptObject.OriginalSource, DbScriptObject.Buddy, Nearest(step.Goal!.Target.Entry, step.Goal.SearchDistance) with { IsGameObject = step.Goal.Target.Kind == SpellTargetKind.GameObject ? true : null });
        var hasTarget = step.Kind is SceneStepKind.Cast or SceneStepKind.Attack or SceneStepKind.Turn && !step.TargetsSelf;
        var isOnSelf = step.Kind == SceneStepKind.Cast && step.TargetsSelf;
        if (Actor.Of(step) != leader)
            return new Roles(DbScriptObject.Buddy, isOnSelf ? DbScriptObject.Buddy
                : hasTarget && step.TargetEntry == leader.Entry ? DbScriptObject.OriginalSource : DbScriptObject.OriginalTarget, BuddyOf(step));
        var buddy = hasTarget && step.TargetEntry is { } target ? Nearest(target, step.TargetSearchDistance) : null;
        return new Roles(DbScriptObject.OriginalSource, isOnSelf ? DbScriptObject.OriginalSource : buddy != null ? DbScriptObject.Buddy : DbScriptObject.OriginalTarget, buddy);
    }

    private static DbScriptBuddy BuddyOf(SceneStep step) => step.SpawnGuid is { } guid ? new DbScriptBuddy(DbScriptBuddyMode.ByGuid, step.Entry, guid) : Nearest(step.Entry, step.SearchDistance);

    private void Add(Roles roles, DbScriptCommand command, IReadOnlyList<DbScriptParameter> parameters) => AddVariant(roles, command, null, parameters);

    private void AddVariant(Roles roles, DbScriptCommand command, string? variant, IReadOnlyList<DbScriptParameter> parameters) => rows.Add(new DbScriptRow
    {
        Kind = DbScriptRowKind.Step, Command = command, Variant = variant, Source = roles.Source, Target = roles.Target, Buddy = roles.Buddy,
        Params = parameters
    });

    private async Task Write(SceneStep step, Roles roles)
    {
        switch (step.Kind)
        {
            case SceneStepKind.Talk:
                await Talk(step, roles);
                break;
            // the command knows which emotes are states, and 0 resets them
            case SceneStepKind.Emote or SceneStepKind.EmoteState:
                Add(roles, DbScriptCommand.Emote, [new(DbScriptParameters.Emote, step.Id), .. step.OtherEmotes.Take(DbScriptParameters.MaxRandom).Select((emote, i) => new DbScriptParameter(DbScriptParameters.RandomEmote(i + 1), emote))]);
                break;
            case SceneStepKind.Sound:
                Add(roles, DbScriptCommand.Sound, [new(DbScriptParameters.Sound, step.Id)]);
                break;
            case SceneStepKind.Cast:
                await Cast(step, roles);
                break;
            case SceneStepKind.PlayerCast:
                if (!hasPlayer)
                    notes.Add($"The player casts {step.Id}, and has to be the target of the script for it: start the relay from what the player does");
                Add(new Roles(DbScriptObject.OriginalTarget, DbScriptObject.OriginalTarget, null), DbScriptCommand.Cast, [new(DbScriptParameters.Spell, step.Id)]);
                break;
            case SceneStepKind.Move when step.Route is { } route:
                await FollowPath(step, route, roles);
                break;
            case SceneStepKind.Move when step.Position is { } position:
                Move(step, position, roles);
                break;
            case SceneStepKind.Jump when step.Position is { } p:
                var jump = step.Jump ?? JumpSpeed.Default;
                AddVariant(roles, DbScriptCommand.SetMovement, DbScriptParameters.JumpVariant, [new(DbScriptParameters.X, p[0]), new(DbScriptParameters.Y, p[1]),
                    new(DbScriptParameters.Z, p[2]), new(DbScriptParameters.Speed, jump.Horizontal), new(DbScriptParameters.VerticalSpeed, jump.Vertical)]);
                break;
            case SceneStepKind.Teleport when step.Position is { } p:
                AddVariant(roles, DbScriptCommand.Move, DbScriptParameters.TeleportVariant, [new(DbScriptParameters.X, p[0]), new(DbScriptParameters.Y, p[1]),
                    new(DbScriptParameters.Z, p[2]), new(DbScriptParameters.O, step.Orientation ?? 0)]);
                break;
            case SceneStepKind.Turn:
                Turn(step, roles);
                break;
            case SceneStepKind.StandState:
                Add(roles, DbScriptCommand.StandState, [new(DbScriptParameters.StandState, step.Id)]);
                break;
            case SceneStepKind.AnimKit or SceneStepKind.AnimKitState:
                notes.Add(SceneNotes.NoAnimKit(step));
                break;
            case SceneStepKind.AddNpcFlags or SceneStepKind.RemoveNpcFlags:
                var mode = step.Kind == SceneStepKind.AddNpcFlags ? DbScriptFlagsMode.Add : DbScriptFlagsMode.Remove;
                Add(roles, DbScriptCommand.NpcFlags, [new(DbScriptParameters.NpcFlags, step.Id), new(DbScriptParameters.Mode, (int)mode)]);
                break;
            case SceneStepKind.AddUnitFlags or SceneStepKind.RemoveUnitFlags:
                var change = step.Kind == SceneStepKind.AddUnitFlags ? DbScriptFlagsMode.Add : DbScriptFlagsMode.Remove;
                Add(roles, DbScriptCommand.UnitFlags, [new(DbScriptParameters.UnitFlags, step.Id), new(DbScriptParameters.Mode, (int)change)]);
                break;
            case SceneStepKind.Faction:
                Add(roles, DbScriptCommand.Faction, [new(DbScriptParameters.Faction, step.Id)]);
                break;
            case SceneStepKind.UpdateTemplate:
                Add(roles, DbScriptCommand.UpdateTemplate, [new(DbScriptParameters.NewCreature, step.Id)]);
                break;
            case SceneStepKind.KillCredit:
                if (!hasPlayer)
                    notes.Add($"The credit {step.Id} needs the player as the target of the script: start the relay from what the player does");
                Add(roles, DbScriptCommand.KillCredit, [new(DbScriptParameters.Creature, step.Id)]);
                break;
            case SceneStepKind.CompleteQuest:
                if (!hasPlayer)
                    notes.Add($"The quest {step.Id} needs the player as the target of the script: start the relay from what the player does");
                Add(roles, DbScriptCommand.QuestExplored, [new(DbScriptParameters.Quest, step.Id)]);
                break;
            case SceneStepKind.Summon when step.Position != null:
                AddVariant(roles, DbScriptCommand.Summon, step.SummonsActive ? DbScriptParameters.ActiveSummonVariant : null, SummonParameters(step));
                break;
            case SceneStepKind.Equip when step.IsUsualEquipment:
                AddVariant(roles, DbScriptCommand.Equip, DbScriptParameters.UsualEquipmentVariant, []);
                break;
            case SceneStepKind.Equip when step.Equipment is { } held:
                Add(roles, DbScriptCommand.Equip, [new(DbScriptParameters.MainHand, held.MainHand), new(DbScriptParameters.OffHand, held.OffHand), new(DbScriptParameters.Ranged, held.Ranged)]);
                break;
            case SceneStepKind.SummonObject:
                RespawnObject(step);
                break;
            case SceneStepKind.RemoveAura:
                Add(roles, DbScriptCommand.RemoveAura, [new(DbScriptParameters.Spell, step.Id)]);
                break;
            case SceneStepKind.Active:
                Add(roles, DbScriptCommand.Active, [new(DbScriptParameters.Active, step.Id)]);
                break;
            case SceneStepKind.Attack:
                if (step.TargetEntry == null && !hasPlayer)
                    notes.Add($"{step.Entry} attacks the player, who has to be the target of the script: start the relay from what the player does");
                if (!await StartsRelayOfBuddy(step, roles, DbScriptCommand.AttackStart, []))
                    Add(roles, DbScriptCommand.AttackStart, []);
                break;
            case SceneStepKind.Despawn:
                Despawn(roles);
                break;
            case SceneStepKind.Follow:
                notes.Add($"{step.Entry} begins to follow the player at {step.Time} ms (packet {step.Packet}), and no script of the database can start that on this core. It follows on its own when a spell summons it as a guardian or charms it: look for that spell, otherwise it needs a script in the code of the core");
                break;
            default:
                notes.Add(SceneNotes.NotWritten(step));
                break;
        }
    }

    private static int SecondsOf(SceneStep summon) => (summon.StaysMs ?? SceneStep.UsualStayMs) / Amounts.MsPerSecond;

    /// <summary>Which spawns the scene needs, and the database lacks.</summary>
    private void NoteMissingObjects(IReadOnlyList<SceneStep> steps)
    {
        foreach (var same in steps.Where(s => s is { Kind: SceneStepKind.SummonObject, ObjectSpawn: null }).GroupBy(s => s.Id))
            notes.Add($"The object {same.Key} appears (packet {same.First().Packet}), and no spell makes it: scripts can only respawn objects. Add a spawn at " +
                      string.Join(" and at ", same.Select(s => $"{ScenePosition.Of(s.Position)} (facing {s.Orientation:0.##})")) +
                      $" with a negative spawntimesecsmin and spawntimesecsmax (-{SecondsOf(same.First())}), so it waits for the script, and replace the comment by the command {(int)DbScriptCommand.RespawnObject}");
    }

    /// <summary>No script can summon an object, they are spawns which wait for it.</summary>
    private void RespawnObject(SceneStep step)
    {
        var stays = SecondsOf(step);
        if (step.ObjectSpawn is not { } spawn)
        {
            rows.Add(DbScriptRow.Comment($"The object {step.Id} appears"));
            return;
        }
        // several of an entry: each one by its guid
        if (objectsOf.Contains(step.Id))
            Add(new Roles(DbScriptObject.OriginalSource, DbScriptObject.OriginalTarget, null), DbScriptCommand.RespawnObject, [new(DbScriptParameters.GameObject, spawn), new(DbScriptParameters.DespawnDelay, stays)]);
        else
            AddVariant(new Roles(DbScriptObject.Buddy, DbScriptObject.OriginalTarget, Nearest(step.Id, step.TargetSearchDistance) with { IsGameObject = true }), DbScriptCommand.RespawnObject,
                DbScriptParameters.RespawnBuddyVariant, [new(DbScriptParameters.DespawnDelay, stays)]);
    }

    /// <summary>The command despawns its target.</summary>
    private void Despawn(Roles roles) =>
        Add(roles with { Source = DbScriptObject.OriginalSource, Target = roles.Source }, DbScriptCommand.Despawn, [new(DbScriptParameters.DespawnDelay, 0)]);

    private async Task Talk(SceneStep step, Roles roles)
    {
        var hasVoice = false;
        if (lines.Texts.Of(step.Text ?? "") is { } text && await lines.ParametersOf(step) is { } said)
        {
            Add(roles, DbScriptCommand.Talk, said);
            hasVoice = text.SoundEntriesId != 0 || text.Sound1 != 0 || text.Sound2 != 0;
            if (step.Id != 0 && text.EmoteId1 == 0)
                Add(roles, DbScriptCommand.Emote, [new(DbScriptParameters.Emote, step.Id)]);
        }
        else
        {
            rows.Add(DbScriptRow.Comment($"{step.Entry} says: {step.Text}"));
            notes.Add($"broadcast_text has no '{step.Text}': add it and replace the comment by a Talk step");
        }
        if (step.Voice != 0 && !hasVoice)
            Add(roles, DbScriptCommand.Sound, [new(DbScriptParameters.Sound, step.Voice)]);
    }

    /// <summary>A row has only one buddy: the actor gets a relay of its own, where the other one is the buddy.</summary>
    /// <returns>false = it needs none, or the other one is not known</returns>
    private async Task<bool> StartsRelayOfBuddy(SceneStep step, Roles roles, DbScriptCommand command, IReadOnlyList<DbScriptParameter> parameters)
    {
        if (!HasNoRow(step, roles) || step.TargetEntry is not { } target)
            return false;
        var ofActor = newestRelay = await freeIds.FindRelay(mainEntry, newestRelay + 1);
        scripts.Add(DbScript(DbScriptTable.Relay, ofActor, [new DbScriptRow
        {
            Kind = DbScriptRowKind.Step, Command = command, Source = DbScriptObject.OriginalSource, Target = DbScriptObject.Buddy, Buddy = Nearest(target, step.TargetSearchDistance), Params = [.. parameters]
        }]));
        Add(roles, DbScriptCommand.StartRelay, [new(DbScriptParameters.Relay, ofActor)]);
        return true;
    }

    private static bool HasNoRow(SceneStep step, Roles roles) => roles is { IsByBuddy: true, Target: DbScriptObject.OriginalTarget } && !step.TargetsPlayer;

    private async Task Cast(SceneStep step, Roles roles)
    {
        if (await StartsRelayOfBuddy(step, roles, DbScriptCommand.Cast, [new(DbScriptParameters.Spell, step.Id)]))
            return;
        if (HasNoRow(step, roles))
            notes.Add($"{step.Entry} casts {step.Id} on something unknown: the draft casts it on the target of the script, fix the target");
        Add(roles, DbScriptCommand.Cast, [new(DbScriptParameters.Spell, step.Id)]);
    }

    private async Task FollowPath(SceneStep step, SceneRoute route, Roles roles)
    {
        var same = routes.FindIndex(p => p.Route.Points.SequenceEqual(route.Points));
        var path = same != -1 ? routes[same].Path : await freeIds.FindPath(step.Entry, lastPath + 1);
        if (same == -1)
        {
            routes.Add((route, path));
            lastPath = path;
            paths.Add(DraftPath(path, route.Points));
            notes.Add($"{step.Entry} goes on a path of {route.Points.Count} points (packet {step.Packet}), " +
                      $"up to {route.Deviation:0} yd away from the straight line: the draft adds it as the {MangosWaypointRow.Table} {path}{step.FacingAfterPath}");
        }
        StartPath(step, route, path, roles);
    }

    private static SniffScriptDraft DraftPath(long path, IReadOnlyList<ScenePosition> points, IReadOnlyList<long?>? scriptsOfPoints = null) => SniffScriptDraft.Insert(MangosWaypointRow.Table,
        points.Select((point, i) => new MangosWaypointRow { PathId = path, Point = i + 1, X = point.X, Y = point.Y, Z = point.Z, ScriptId = scriptsOfPoints?[i] ?? 0 }).ToList());

    private void StartPath(SceneStep step, SceneRoute route, long path, Roles roles)
    {
        runs[Actor.Of(step)] = step.Runs;
        AddVariant(roles, DbScriptCommand.SetMovement, DbScriptParameters.SplineVariant, [new(DbScriptParameters.PathId, path),
            new(DbScriptParameters.Flags, (int)DbScriptMovementFlags.WaypointPath),
            new(DbScriptParameters.ForcedMovement, (int)(step.Runs ? DbScriptForcedMovement.Run : DbScriptForcedMovement.Walk)),
            new(DbScriptParameters.Speed, route.IsSmooth ? Math.Round(route.Speed, 2) : 0)]);
    }

    private bool CanGoLongWay(SceneStep step) => Table == DbScriptTable.Relay && Actor.Of(step) == leader && (way == null || isAtEndOfWay);

    /// <summary>The next step begins at another point of the way. The others are the buddies of the leader there.</summary>
    private bool IsAtNextPoint(SceneStep step) => way != null && !isAtEndOfWay &&
        step.Time - time > (Actor.Of(step) == leader || way.IsAtEnd(step.Time) ? SceneWay.SamePlaceMs : SceneWay.LongPauseMs);

    private async Task GoLongWay(SceneStep step, SceneRoute route)
    {
        var path = await freeIds.FindPath(step.Entry, lastPath + 1);
        lastPath = path;
        way = new SceneWay<long>(route, path, step.Time, step.Time + step.MovesMs);
        ways.Add(way);
        isAtEndOfWay = false;
        notes.Add(SceneWay.Describe(step, $"{MangosWaypointRow.Table} {path}"));
        StartPath(step, route, path, RolesOf(step));
    }

    /// <summary>The next point has a script of its own.</summary>
    private async Task GoOnAtPoint(SceneWay<long> on, long moment)
    {
        FinishScript();
        newestOfWay = await freeIds.FindMovementScript(mainEntry, newestOfWay + 1);
        (rows, current, time, isAtEndOfWay) = ([], new DbScriptReference(DbScriptTable.CreatureMovement, newestOfWay), on.StartAt(moment, newestOfWay), on.IsAtEnd(moment));
    }

    // ---- a thing where it does something ------------------------------------------------------------

    /// <summary>In whole yards, on top of the sizes of both.</summary>
    private const float UsualSizes = 0.8f;

    /// <summary>A row has one buddy: only the source of the script can go to a thing.</summary>
    private bool GoesToThing(SceneStep step) => step is { Kind: SceneStepKind.Move or SceneStepKind.Turn, Goal: not null } && Actor.Of(step) == leader;

    /// <summary>The script which the core starts at the end of the move has no player, and nobody can do something on the way.</summary>
    private bool WaitsForArrival(IReadOnlyList<SceneStep> steps, int index) => Table == DbScriptTable.Relay && steps[index].Kind == SceneStepKind.Move && way == null && index + 1 < steps.Count &&
        steps[index + 1].Time >= steps[index].Time + steps[index].MovesMs - SceneWay.SamePlaceMs && !steps.Skip(index + 1).Any(s => s.TargetsPlayer || s.ToPlayer);

    /// <summary>Each spawn has another way to the thing: the core starts the next script when it is there.</summary>
    private async Task GoOnAtThing(SceneStep step)
    {
        var next = newestRelay = await freeIds.FindRelay(mainEntry, newestRelay + 1);
        GoToThing(step, RolesOf(step), next);
        FinishScript();
        (rows, current, time) = ([], new DbScriptReference(DbScriptTable.Relay, next), step.Time + step.MovesMs);
    }

    private void GoToThing(SceneStep step, Roles roles, long relay)
    {
        SetRun(step, roles);
        var distance = Math.Max(0, (int)MathF.Round((step.Goal!.Yards ?? 0) - UsualSizes));
        Add(roles, DbScriptCommand.MoveDynamic, [new(DbScriptParameters.FixedDistance, distance), new(DbScriptParameters.Relay, relay)]);
    }

    // ---- an enemy has to die first ------------------------------------------------------------------

    private SceneDeath? DeathBefore(IReadOnlyList<SceneStep> steps, int index)
    {
        if (Table != DbScriptTable.Relay || leader.Entry != mainEntry)
            return null;
        // (somebody else can do something before the one who waits for it)
        for (int i = index; i < steps.Count; ++i)
            if (steps[i].After is { } death && Actor.Of(steps[i]) == leader)
                return death.Time > time && death.Time <= steps[index].Time && (way == null || isAtEndOfWay || way.IsAtEnd(death.Time)) ? death : null;
        return null;
    }

    /// <summary>The fight takes another time in each play.</summary>
    private async Task GoOnAfter(SceneDeath death, bool needsPlayer)
    {
        FinishScript();
        awaited.Add(death);
        newestRelay = await freeIds.FindRelay(mainEntry, newestRelay + 1);
        (rows, current, time, isAtEndOfWay, isReversed) = ([], new DbScriptReference(DbScriptTable.Relay, newestRelay), death.Time, true, needsPlayer);
        if (needsPlayer)
        {
            // only the dead one knows who killed it
            events.Add((death.Entry, new EventAiEvent { Id = EventAiEventType.Death, Actions = [new EventAiAction(EventAiActionType.SendAiEvent, [DeathSignal, DeathSignalYards, (long)EventAiTarget.Invoker])] }));
            events.Add((mainEntry, new EventAiEvent { Id = EventAiEventType.ReceiveAiEvent, Flags = EventAiEventFlags.Repeatable, Params = [DeathSignal, death.Entry],
                Actions = [StartRelayAction(newestRelay, EventAiTarget.Invoker)] }));
        }
        else
            events.Add((mainEntry, new EventAiEvent { Id = EventAiEventType.SummonedDies, Flags = EventAiEventFlags.Repeatable, Params = [death.Entry], Actions = [StartRelayAction(newestRelay)] }));
    }

    private void SetRun(SceneStep step, Roles roles)
    {
        if (!runs.TryGetValue(Actor.Of(step), out var running) || running != step.Runs)
            Add(roles with { Target = DbScriptObject.OriginalTarget, Buddy = roles.IsByBuddy ? roles.Buddy : null }, DbScriptCommand.SetRun, [new(DbScriptParameters.Run, step.Runs ? 1 : 0)]);
        runs[Actor.Of(step)] = step.Runs;
    }

    private void Move(SceneStep step, float[] position, Roles roles)
    {
        if (GoesToThing(step))
        {
            GoToThing(step, roles, 0);
            return;
        }
        SetRun(step, roles);
        if (step.Goal is { } goal)
            notes.Add($"{step.Entry} goes to the closest {SceneGoal.Describe(goal.Target)} (packet {step.Packet}), but a row has only one buddy: the draft has the place of this play");
        if (step.ToHome)
            notes.Add($"{step.Entry} goes back to its own place (packet {step.Packet}): the draft has the one of this spawn, the others would go there, too");
        if (step.ToPlayer && hasPlayer)
        {
            Add(roles with { Target = DbScriptObject.OriginalTarget }, DbScriptCommand.MoveDynamic, []);
            return;
        }
        if (step.ToPlayer)
            notes.Add($"{step.Entry} goes to where the player stands (packet {step.Packet}), but nothing gives the script a player: the draft has the place of this play");
        DbScriptParameter[] place = [new(DbScriptParameters.X, position[0]), new(DbScriptParameters.Y, position[1]), new(DbScriptParameters.Z, position[2])];
        Add(roles, DbScriptCommand.Move, step.Orientation is { } o ? [.. place, new(DbScriptParameters.O, o)] : place);
    }

    private void Turn(SceneStep step, Roles roles)
    {
        if (roles is { IsByBuddy: true, Target: DbScriptObject.OriginalSource } or { IsByBuddy: false, Buddy: not null } || step.TargetsPlayer && hasPlayer)
            Add(roles, DbScriptCommand.Face, []);
        else if (step.Orientation is { } facing)
            // a move to nowhere; the target means nothing to it
            Add(new Roles(roles.Source, DbScriptObject.OriginalTarget, roles.IsByBuddy ? roles.Buddy : null), DbScriptCommand.Move, [new(DbScriptParameters.O, facing)]);
    }

    // ---- the source leaves -------------------------------------------------------------------------

    /// <summary>A script stops without its source, so somebody else gets the rest.</summary>
    private async Task GoOnWith(SceneStep next, long leavesAt)
    {
        var rest = newestRelay = await freeIds.FindRelay(mainEntry, newestRelay + 1);
        var isThere = next.AppearedAt is not { } appears || appears <= leavesAt;
        if (isThere)
            Add(new Roles(DbScriptObject.Buddy, DbScriptObject.OriginalTarget, BuddyOf(next)), DbScriptCommand.StartRelay, [new(DbScriptParameters.Relay, rest)]);
        else
            time = next.AppearedAt!.Value;
        Despawn(new Roles(DbScriptObject.OriginalSource, DbScriptObject.OriginalTarget, null));
        FinishScript();
        notes.Add($"{leader.Entry} leaves before the end and a script stops without its source: the rest is the relay {rest} of {next.Entry}, " + (isThere ? "check that it is there by then"
            : $"which comes {(time - leavesAt).Seconds()} later. Nothing in the draft starts it: do it when the creature is spawned, or draft it as a scene of its own"));
        (rows, current, leader, way) = ([], new DbScriptReference(DbScriptTable.Relay, rest), Actor.Of(next), null);
    }

    /// <summary>Who goes on with the scene after the step in which its actor leaves: rather one who acted already, then one who is there.</summary>
    /// <returns>null = nobody does anything after it</returns>
    private static SceneStep? FindSuccessor(IReadOnlyList<SceneStep> steps, int leaves)
    {
        SceneStep? any = null;
        for (int i = leaves + 1; i < steps.Count; ++i)
        {
            var step = steps[i];
            if (Actor.Of(step) == Actor.Of(steps[leaves]))
                continue;
            if (any == null || any.AppearedAt > steps[leaves].Time && !(step.AppearedAt > steps[leaves].Time))
                any = step;
            for (int j = 0; j < leaves; ++j)
                if (Actor.Of(steps[j]) == Actor.Of(step))
                    return step;
        }
        return any;
    }
}
