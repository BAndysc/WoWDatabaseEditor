using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Drafts.Models;

namespace WDE.PacketViewer.Extraction.Verification;

public partial class SmartScriptSceneReader
{
    /// <summary>Writes the actions of an event, and of everything it starts, on one line of time.</summary>
    private sealed partial class Expansion(Library library, ScriptedScene scene)
    {
        /// <summary>A creature on a path which the script started.</summary>
        private sealed class Walk
        {
            public required SmartActor Actor { get; init; }
            public required uint Path { get; init; }
            /// <summary>The script leads it. Otherwise it walks like a creature without a script, and the points have other events.</summary>
            public required bool IsEscort { get; init; }
            /// <summary>Whose path it is, the ones of the movement tell in each point if the creature runs.</summary>
            public required SmartPathSource Source { get; init; }
            public required bool IsOptional { get; init; }
            /// <summary>Where it starts, null = where the walk before it ends.</summary>
            public ScenePosition? From { get; init; }
            /// <summary>What the script does after the start is no part of it.</summary>
            public required bool Runs { get; set; }
            /// <summary>When it goes on: a script can make a pause.</summary>
            public TimeRange GoesAt { get; set; }
            /// <summary>What the script does when it is at the end, null = nothing.</summary>
            public Func<TimeRange, Task>? AtEnd { get; set; }
        }

        private readonly Dictionary<SmartActor, bool> runs = new();
        /// <summary>In yards per second, only what a script set.</summary>
        private readonly Dictionary<(SmartActor Of, bool Runs), float> speeds = new();
        /// <summary>Where they are, as far as it is known without the walks which are not followed yet.</summary>
        private readonly Dictionary<SmartActor, ScenePosition> places = new();
        private readonly Dictionary<SmartActor, ScenePosition> endsOfWalks = new();
        private readonly Dictionary<SmartActor, Walk> walks = new();
        private readonly Queue<Walk> newWalks = new();
        /// <summary>What each script stored, by the id.</summary>
        private readonly Dictionary<(SmartActor Of, long Id), SmartTarget> stored = new();
        /// <summary>The one whose points are visited now.</summary>
        private Walk? current;
        /// <summary>When each one is where its last move goes.</summary>
        private readonly Dictionary<SmartActor, TimeRange> arrivals = new();
        /// <summary>When the last timed list of each creature ends.</summary>
        private readonly Dictionary<SmartActor, TimeRange> busyUntil = new();
        private LostReason lost;
        /// <summary>When the script of a creature lets it despawn itself: the rest of its lists never runs.</summary>
        private readonly Dictionary<SmartActor, int> goneAt = new();
        /// <summary>The event of the current step lacks the flag for it.</summary>
        private bool stopsUnderControl;
        /// <summary>The movement type of a creature which goes to a point.</summary>
        private const int PointMotionType = 8;

        /// <summary>A player who does not fight starts it.</summary>
        public bool IsInPeace { get; init; }

        /// <summary>The events which came at the points of paths, by the creature.</summary>
        public Dictionary<SmartActor, HashSet<int>> EventsOfPaths { get; } = new();

        /// <summary>Goes along the paths which were started, once, with the events of their points.</summary>
        public async Task FollowPaths()
        {
            for (int i = 0; i < MaxPaths && newWalks.TryDequeue(out var walk); ++i)
                await Follow(current = walk);
            current = null;
            if (newWalks.Count > 0)
                scene.Notes.Add($"More than {MaxPaths} paths are started, the rest is left out");
        }

        private async Task Follow(Walk walk)
        {
            // another one was started in the same moment: it never goes there
            if (walks[walk.Actor] is var last && last != walk && last.GoesAt.Min <= walk.GoesAt.Min)
                return;
            var name = $"path {walk.Path}";
            var points = await (walk.Source == SmartPathSource.Movement ? library.MovementPathOf(walk.Path) : library.PathOf(walk.Path));
            if (points.Count == 0)
            {
                scene.AddMissing(name);
                return;
            }
            scene.Notes.Add($"The times on the {name} are computed from the distances and the speed");
            var template = await library.TemplateOf(walk.Actor.Entry);
            var from = walk.From ?? (endsOfWalks.TryGetValue(walk.Actor, out var end) ? (ScenePosition?)end : null)
                ?? await library.StartOf(walk.Actor.Entry, points[0].Position) ?? points[0].Position;
            var (reached, ended) = walk.IsEscort ? (SmartEventType.WaypointReached, SmartEventType.WaypointEnded) : (SmartEventType.MovementPathReached, SmartEventType.MovementPathEnded);
            var leaves = walk.GoesAt;
            var time = leaves;
            var route = new List<ScenePosition> { from };
            for (int i = 0; i < points.Count; ++i)
            {
                var point = points[i];
                var isRunning = point.Runs ?? walk.Runs;
                var travel = PathTravel.TimeOf(from.DistanceTo(point.Position), point.Velocity is > 0 and var velocity ? velocity : speeds.TryGetValue((walk.Actor, isRunning), out var set) ? set : PathTravel.SpeedOf(isRunning, template));
                time = time.Later(travel);
                scene.Travels.Add(new EstimatedTravel(time, travel.Length));
                from = places[walk.Actor] = endsOfWalks[walk.Actor] = point.Position;
                route.Add(from);
                walk.GoesAt = time;
                bool IsHere(SmartEvent e) => (e.Params[0] == library.AnyPoint || e.Params[0] == point.Id) && (e.Params[1] == 0 || e.Params[1] == walk.Path);
                await StartOfPath(walk, reached, IsHere, time);
                if (i == points.Count - 1)
                {
                    await StartOfPath(walk, ended, IsHere, time);
                    if (walk.AtEnd is { } atEnd)
                        await atEnd(time);
                }
                var goes = walk.GoesAt.Later(point.WaitMs);
                // it goes without a stop to where it stops
                if (goes != time || i == points.Count - 1)
                {
                    scene.Steps.Add(new ScriptedStep
                    {
                        Place = new ScriptRow(name, i), Kind = SceneStepKind.Move, Entry = walk.Actor.Entry, Time = leaves, Position = point.Position, Runs = isRunning, IsOptional = walk.IsOptional,
                        Route = route, Arrival = time
                    });
                    route = [from];
                    leaves = goes;
                }
                time = goes;
                // another path instead of the rest: the clients were told about all of this one
                if (walks[walk.Actor] is var next && next != walk && next.GoesAt.Min <= time.Min)
                {
                    if (route.Count > 1)
                        scene.Steps.Add(new ScriptedStep
                        {
                            Place = new ScriptRow(name, i), Kind = SceneStepKind.Move, Entry = walk.Actor.Entry, Time = leaves, Position = points[^1].Position,
                            Runs = isRunning, IsOptional = walk.IsOptional,
                            Route = [.. route, .. points.Skip(i + 1).Select(p => p.Position)], Arrival = time
                        });
                    return;
                }
            }
        }

        /// <summary>It goes away: where it is then tells only the walk.</summary>
        private ScenePosition? Leave(SmartActor actor) => places.Remove(actor, out var place) ? place : null;

        private async Task StartOfPath(Walk walk, SmartEventType id, Func<SmartEvent, bool> isIt, TimeRange time)
        {
            var started = EventsOfPaths.TryGetValue(walk.Actor, out var known) ? known : EventsOfPaths[walk.Actor] = new();
            started.UnionWith(await Start(walk.Actor, id, isIt, time, walk.IsOptional, 0));
        }

        public async Task<TimeRange> Add(SmartEvent e, string script, int row, SmartActor self, TimeRange time, bool isOptional, int depth)
        {
            var (before, controlBefore) = (lost, stopsUnderControl);
            stopsUnderControl = e.Flags?.HasFlag(SmartEventFlags.WhileCharmed) != true;
            time = await AddFrom(0, e.Actions ?? [], new ScriptRow(script, row), self, time, isOptional || e.Chance is < Always, depth);
            (lost, stopsUnderControl) = (before, controlBefore);
            return time;
        }

        /// <returns>when the last action is done, as far as nothing has to wait for a path</returns>
        private async Task<TimeRange> AddFrom(int first, IReadOnlyList<SmartAction> actions, ScriptRow place, SmartActor self, TimeRange time, bool isOptional, int depth)
        {
            for (int i = first; i < actions.Count; ++i)
            {
                if (actions[i].Id is SmartActionType.After or SmartActionType.Wait)
                    time = time.Later(new TimeRange((int)actions[i].Params[0], (int)actions[i].Params[1]));
                else if (actions[i].Id == SmartActionType.AfterMovement)
                {
                    if (i > first && actions[i - 1].Id == SmartActionType.WaypointStart && walks.TryGetValue(self, out var walk))
                    {
                        var next = i + 1;
                        walk.AtEnd = end => AddFrom(next, actions, place, self, end, isOptional, depth);
                        return time;
                    }
                    time = arrivals.GetValueOrDefault(self, time);
                }
                else if (actions[i].Id != SmartActionType.BeginInlineActionList)
                    await Add(actions[i], place with { Action = i }, self, time, isOptional, depth);
                else if (IsInPeace && (SmartActionListTimer)actions[i].Params[0] == SmartActionListTimer.InCombat)
                    lost = LostReason.OnlyInFight;
            }
            return time;
        }

        /// <summary>Each row waits after the one before it.</summary>
        public async Task AddTimedList(long id, SmartActor self, TimeRange time, bool isOptional, int depth)
        {
            var (events, _) = await library.EventsOf(new SmartScriptReference(id, SmartScriptType.TimedActionList));
            if (events.Count == 0)
                scene.AddMissing($"timed action list {id}");
            for (int i = 0; i < events.Count; ++i)
            {
                time = time.Later(new TimeRange((int)events[i].Params[0], (int)events[i].Params[1]));
                time = await Add(events[i], $"{SmartScriptType.TimedActionList} {id}", i, self, time, isOptional, depth);
            }
        }

        /// <summary>A list which an action starts: it can be refused, or its timer can stand still.</summary>
        private async Task CallTimedList(SmartAction action, SmartActor actor, TimeRange time, bool isOptional, int depth)
        {
            var before = lost;
            var (events, _) = await library.EventsOf(new SmartScriptReference(action.Params[0], SmartScriptType.TimedActionList));
            if (action.Params[2] == 0 && busyUntil.TryGetValue(actor, out var busy) && time.Min <= busy.Min)
                lost = LostReason.ListIsRefused;
            else
            {
                if (IsInPeace && (SmartActionListTimer)action.Params[1] == SmartActionListTimer.InCombat)
                    lost = LostReason.OnlyInFight;
                if (!isOptional && events.Count > 0)
                    busyUntil[actor] = events.Aggregate(time, (end, row) => end.Later(new TimeRange((int)row.Params[0], (int)row.Params[1])));
            }
            await AddTimedList(action.Params[0], actor, time, isOptional, depth + 1);
            lost = before;
        }

        private async Task Add(SmartAction action, ScriptRow place, SmartActor self, TimeRange time, bool isOptional, int depth)
        {
            if (depth > MaxDepth || scene.Steps.Count > MaxSteps)
            {
                scene.Notes.Add("The scripts start each other for ever, the rest is left out");
                return;
            }
            action = action with { Source = FromStored(action.Source, self), Target = FromStored(action.Target, self) };
            foreach (var target in new[] { action.Source, action.Target })
                if (target is { Id: SmartTargetType.ClosestCreature } && target.Params[1] is > 0 and var yards)
                    scene.Searches.Add(new ScriptedSearch(place, self.Entry, (uint)target.Params[0], (int)yards, time));
            var actor = action.Id == SmartActionType.Talk ? action.Source.SpeakerOf(self) : action.Source.ActorOf(self);
            if (!await Steer(action, place, self, actor, time, isOptional, depth))
                await AddStep(action, place, self, actor, time, isOptional, depth);
        }

        /// <summary>What nobody sees by itself: it starts other events and lists, or changes how the next steps look.</summary>
        /// <returns>false = it is none of these</returns>
        private async Task<bool> Steer(SmartAction action, ScriptRow place, SmartActor self, SmartActor actor, TimeRange time, bool isOptional, int depth)
        {
            switch (action.Id)
            {
                case SmartActionType.CallTimedActionList when actor.Entry != 0:
                    await CallTimedList(action, actor, time, isOptional, depth);
                    return true;
                case SmartActionType.CallRandomTimedActionList or SmartActionType.CallRandomRangeTimedActionList when actor.Entry != 0:
                    foreach (var list in action.RandomLists())
                        await AddTimedList(list, actor, time, true, depth + 1);
                    return true;
                case SmartActionType.StoreTarget when ReceiverOf(action) is { } toStore:
                    stored[(self, action.Params[0])] = toStore;
                    return true;
                case SmartActionType.SetPhase:
                    await BeginPhase([action.Params[0]], self, time, isOptional, depth);
                    return true;
                case SmartActionType.RandomPhase or SmartActionType.RandomPhaseOfRange:
                    await BeginPhase([.. action.RandomPhases()], self, time, isOptional, depth);
                    return true;
                case SmartActionType.SetData:
                    await SendData(action, place, self, time, isOptional, depth);
                    return true;
                case SmartActionType.CreateTimedEvent when time.Later(new TimeRange((int)action.Params[1], (int)action.Params[2])) is var later:
                    // (e.g. it works again and again after each rest)
                    if (library.IsAfterScene(later))
                        return true;
                    await Start(self, SmartEventType.TimedEventTriggered, e => e.Params[0] == action.Params[0], later, isOptional || action.Params[5] is > 0 and < Always, depth);
                    return true;
                case SmartActionType.TriggerTimedEvent:
                    await Start(self, SmartEventType.TimedEventTriggered, e => e.Params[0] == action.Params[0], time, isOptional, depth);
                    return true;
                case SmartActionType.WaypointStart when actor.Entry != 0:
                    runs[actor] = library.RunsOnPath(action) ?? runs.GetValueOrDefault(actor);
                    if (action.Params[2] != 0)
                        scene.Notes.Add($"The path {action.Params[1]} is walked again and again, only the first time is compared");
                    newWalks.Enqueue(walks[actor] = new Walk { Actor = actor, Path = (uint)action.Params[1], IsEscort = true, Source = SmartPathSource.SmartAi,
                        IsOptional = isOptional, Runs = runs[actor], From = Leave(actor), GoesAt = time });
                    return true;
                case SmartActionType.MovementPathStart when actor.Entry != 0:
                    newWalks.Enqueue(walks[actor] = new Walk
                    {
                        Actor = actor, Path = (uint)action.Params[0], IsEscort = false, Source = (SmartPathSource)action.Params[2], IsOptional = isOptional,
                        Runs = runs.GetValueOrDefault(actor), From = Leave(actor), GoesAt = time
                    });
                    return true;
                case SmartActionType.WaypointPause when walks.TryGetValue(actor, out var walk):
                    walk.GoesAt = time.Later((int)action.Params[0]);
                    return true;
                case SmartActionType.SetRun:
                    runs[actor] = action.Params[0] != 0;
                    if (current?.Actor == actor)
                        current.Runs = runs[actor];
                    return true;
                // (the other kinds are swimming, flying, turning...)
                case SmartActionType.SetMovementSpeed when action.Params[0] is WalkingSpeed or RunningSpeed:
                    speeds[(actor, action.Params[0] == RunningSpeed)] = library.SpeedOf(action);
                    return true;
            }
            return false;
        }

        private const int WalkingSpeed = 0, RunningSpeed = 1;

        /// <summary>The events which a new phase of the creature with the script let run, by the creature.</summary>
        public Dictionary<SmartActor, HashSet<int>> EventsOfPhases { get; } = new();

        /// <summary>The events of deaths and of hits by the player which came with the scene, by the creature.</summary>
        public Dictionary<SmartActor, HashSet<int>> EventsOfPlay { get; } = new();

        /// <summary>The spells whose hits a script makes.</summary>
        private readonly HashSet<(SmartActor Of, uint Spell)> hits = [];

        private Task<IReadOnlyList<int>> Hit(SmartActor actor, uint spell, TimeRange time, bool isOptional, int depth)
        {
            hits.Add((actor, spell));
            return Start(actor, SmartEventType.SpellHit, e => e.Params[0] == spell, time, isOptional, depth);
        }

        /// <summary>What the player does in the sniff, and no script: the deaths of who acts in the scene, and the answers to hits.</summary>
        /// <param name="main">the owner of the script</param>
        /// <param name="startedBy">the event of the scene: a hit which starts it is no other one</param>
        /// <param name="startsAt">when the script starts, from the start of the scene</param>
        public async Task AddPlay(SmartActor main, SmartEvent startedBy, long startsAt)
        {
            if (startedBy.Id == SmartEventType.SpellHit)
                hits.Add((main, (uint)startedBy.Params[0]));
            await AddDeaths(main, startsAt);
            var ofScripts = hits.ToHashSet();
            foreach (var hit in library.Steps.Where(s => s.Hit != null).Select(s => (s.Entry, s.Actor, Hit: s.Hit!.Value)).DistinctBy(h => (h.Actor, h.Hit.Spell, h.Hit.Time)).ToList())
                if (ActorOf(hit.Entry, main) is { } actor && !ofScripts.Contains((actor, hit.Hit.Spell)))
                    Remember(actor, await Start(actor, SmartEventType.SpellHit, e => e.Params[0] == hit.Hit.Spell, At(hit.Hit.Time - startsAt), false, 0));
        }

        private static TimeRange At(long time) => new((int)time, (int)time);

        private void Remember(SmartActor actor, IEnumerable<int> events) => (EventsOfPlay.TryGetValue(actor, out var known) ? known : EventsOfPlay[actor] = []).UnionWith(events);

        /// <returns>null = it has no part in the scene of this script</returns>
        private SmartActor? ActorOf(uint entry, SmartActor main) => !scene.Steps.Exists(s => s.Entry == entry) && !scene.Summons.Exists(s => s.Entry == entry) ? null
            : entry == main.Entry ? main : new SmartActor(entry);

        /// <summary>No script tells how long a fight takes.</summary>
        private async Task AddDeaths(SmartActor main, long startsAt)
        {
            foreach (var (entry, time) in library.Deaths.OrderBy(d => d.TimeMs).ToList())
                if (time > SceneBuilder.SameMomentMs && ActorOf(entry, main) is { } dead)
                    Remember(dead, await Start(dead, SmartEventType.Death, _ => true, At(time - startsAt), false, 0));
        }

        /// <summary>A random one of the phases begins: the timers of its events stood still until then.</summary>
        private async Task BeginPhase(IReadOnlyCollection<long> phases, SmartActor self, TimeRange time, bool isOptional, int depth)
        {
            var mask = phases.Where(p => p > 0).Aggregate(0L, (all, phase) => all | 1L << (int)(phase - 1));
            var known = EventsOfPhases.TryGetValue(self, out var before) ? before : EventsOfPhases[self] = [];
            var (events, _) = await library.EventsOf(self);
            // (phases can follow each other for ever)
            for (int i = 0; i < events.Count; ++i)
                if (events[i] is { Id: SmartEventType.Update or SmartEventType.UpdateOutOfCombat, Phases: { } ofEvent } timer && (ofEvent & mask) != 0 && known.Add(i))
                    await Start(self, timer.Id, e => ReferenceEquals(e, timer), time.Later(new TimeRange((int)timer.Params[0], (int)timer.Params[1])), isOptional || (mask & ~ofEvent) != 0, depth);
        }

        private async Task SendData(SmartAction action, ScriptRow place, SmartActor self, TimeRange time, bool isOptional, int depth)
        {
            var receiver = ReceiverOf(action);
            if (receiver.GameObjectOf() is { } gameObject)
            {
                await SendToGameObject(action, place, self, gameObject, time);
                return;
            }
            var receivedBy = receiver.ActorOf(self);
            if ((await Start(receivedBy, SmartEventType.DataSet, e => IsDataOf(e, action), time, isOptional, depth)).Count > 0)
                return;
            var who = receivedBy.Entry == 0 ? "something which is no known creature" : receivedBy.Entry.ToString();
            TellNobodyWaits(action, place, self, who, time);
        }

        private async Task AddStep(SmartAction action, ScriptRow place, SmartActor self, SmartActor actor, TimeRange time, bool isOptional, int depth)
        {
            // the source is the one who gets it, or what appears
            if (action.Id is SmartActionType.CallKilledMonster or SmartActionType.CallEventHappens or SmartActionType.CallGroupEventHappens or SmartActionType.RespawnObject)
                actor = self;
            if (action.Id == SmartActionType.InvokerCast || actor.Entry == 0 && action.Id is SmartActionType.Cast or SmartActionType.CrossCast)
            {
                await CastByInvoker(action, self, time, isOptional, depth);
                return;
            }
            if (actor.Entry == 0)
                return;
            if (action.Id == SmartActionType.Talk && (await library.LinesOf(actor.Entry, action.Params[0])).Count == 0)
            {
                scene.Failures.Add(new ScriptedFailure(place, time, $"{actor.Entry}: Talk group {action.Params[0]}", "The group is not in creature_text: nothing is said"));
                return;
            }
            if (await Read(action, actor) is not { } step)
            {
                scene.Notes.Add($"Not compared: {action.Name ?? action.Id.ToString()}");
                return;
            }
            if (step.Kind == SceneStepKind.Move && speeds.TryGetValue((actor, step.Runs ?? false), out var ownSpeed))
                step = step with { Speed = ownSpeed };
            if (step is { Kind: SceneStepKind.Move, Position: { } goal })
                arrivals[actor] = await ArrivalOf(actor, goal, time);
            else if (step.Relative is { } relative)
                arrivals[actor] = await ArrivalAfter(actor, relative.Yards, time);
            else if (step.Goal != null && step.Kind == SceneStepKind.Move || step.ToHome)
            {
                places.Remove(actor);
                arrivals[actor] = ways.NextArrival(actor.Entry, step.Goal, time, scene);
            }
            if (step is { Kind: SceneStepKind.Move or SceneStepKind.Jump or SceneStepKind.Teleport, Position: { } position })
                places[actor] = position;
            if (step.Kind == SceneStepKind.Despawn)
                time = time.Later((int)action.Params[0]);
            var isForFighter = IsInPeace && step.Kind == SceneStepKind.KillCredit && action.Source is null
                or { Id: SmartTargetType.None or SmartTargetType.Self } && action.Target is null or { Id: SmartTargetType.None or SmartTargetType.Self };
            step = step with
            {
                Place = place, Time = time, IsOptional = isOptional || step.IsOptional, IsOfAll = action.Source.IsAllCreatures(), Runner = self.Entry,
                StopsUnderControl = stopsUnderControl,
                Lost = lost != LostReason.None ? lost : goneAt.TryGetValue(self, out var gone) && time.Min > gone ? LostReason.SourceIsGone : isForFighter ? LostReason.NoFighter : LostReason.None
            };
            if (step is { Kind: SceneStepKind.Despawn, IsOptional: false } && actor == self)
                goneAt.TryAdd(self, time.Max);
            scene.Steps.Add(step);
            if (action.Id == SmartActionType.SetNpcFlags)
                scene.Steps.Add(step with { Kind = SceneStepKind.RemoveNpcFlags, Ids = [~(uint)action.Params[0]], IsOptional = true });
            await StartFollowing(action, step, self, actor, time, isOptional, depth);
        }

        /// <summary>Mostly the player: what they cast is no step of a creature, but the script goes on with whom it hits and what it summons.</summary>
        private async Task CastByInvoker(SmartAction action, SmartActor self, TimeRange time, bool isOptional, int depth)
        {
            var spell = (uint)action.Params[0];
            foreach (var creature in library.SummonedBy(spell))
                await Summon(new SmartActor(0), creature, null, time, isOptional, depth);
            var hit = action.Target.ActorOf(self);
            await Hit(hit, spell, time.Later(library.CastTimeOf(spell)), isOptional, depth);
        }

        /// <summary>It goes straight to the place, so it can be late when something is in the way.</summary>
        private async Task<TimeRange> ArrivalOf(SmartActor actor, ScenePosition goal, TimeRange time)
        {
            var start = places.TryGetValue(actor, out var place) ? place : await library.StartOf(actor.Entry, goal);
            if (start is not { } from)
                return ways.ArrivalAt(actor.Entry, goal, time, scene);
            return await ArrivalAfter(actor, from.DistanceTo(goal), time);
        }

        private async Task<TimeRange> ArrivalAfter(SmartActor actor, float yards, TimeRange time)
        {
            var isRunning = runs.GetValueOrDefault(actor);
            var travel = PathTravel.TimeOf(yards, speeds.TryGetValue((actor, isRunning), out var own) ? own : PathTravel.SpeedOf(isRunning, await library.TemplateOf(actor.Entry)));
            var arrival = time.Later(travel);
            scene.Travels.Add(new EstimatedTravel(arrival, travel.Length));
            return arrival;
        }

        private readonly SeenWays ways = new(library.Steps);

        /// <summary>The point of the moves without a place, on most cores.</summary>
        private const int PointOfRelativeMoves = 0xFFFFFE;

        private bool IsArrival(SmartEvent e, SmartAction move) => (e.Params[0] is 0 or PointMotionType) &&
            (e.Params[1] == library.AnyPoint || e.Params[1] == move.Params[0] || move.Id != SmartActionType.MoveToPosition && e.Params[1] == PointOfRelativeMoves);

        /// <summary>The events which the step causes: the end of a line, the summoned one appears, the spell hits, it arrives.</summary>
        private async Task StartFollowing(SmartAction action, ScriptedStep step, SmartActor self, SmartActor actor, TimeRange time, bool isOptional, int depth)
        {
            if (action.Id == SmartActionType.Talk && !isOptional)
                await Start(self, SmartEventType.TextOver, e => e.Params[0] == action.Params[0] && (e.Params[1] == 0 || e.Params[1] == actor.Entry),
                    time.Later((int)action.Params[1]), isOptional, depth);
            if (action.Id == SmartActionType.MoveToPosition || step.Relative != null)
                await Start(actor, SmartEventType.MovementInform, e => IsArrival(e, action), arrivals.GetValueOrDefault(actor, time), isOptional, depth);
            if (step.ToHome)
                await Start(actor, SmartEventType.ReachedHome, _ => true, arrivals.GetValueOrDefault(actor, time), isOptional, depth);
            if (step is { Kind: SceneStepKind.Summon, Position: { } spawnedAt })
                places[new SmartActor(step.Ids[0])] = spawnedAt;
            if (step.Kind == SceneStepKind.Summon)
                await Summon(actor, step.Ids[0], (SmartSummonType)action.Params[1] is >= SmartSummonType.TimedOrDeadDespawn and <= SmartSummonType.TimedDespawn
                    && action.Params[2] > 0 ? (int)action.Params[2] : null, time, isOptional, depth);
            else if (step.Kind == SceneStepKind.Cast)
            {
                foreach (var creature in library.SummonedBy(step.Ids[0]))
                    await Summon(actor, creature, null, time, isOptional, depth);
                SmartActor[] hit = step.TargetEntry != null ? [action.Target.ActorOf(actor)] : [.. library.HitBy(actor.Entry, step.Ids[0])];
                if (hit.Length == 0 && step.OnSelf == true)
                    hit = [actor];
                foreach (var target in hit)
                    await Hit(target, step.Ids[0], time.Later(library.CastTimeOf(step.Ids[0])), isOptional, depth);
            }
        }

        /// <summary>The editor writes the one who gets something as the source.</summary>
        private static SmartTarget? ReceiverOf(SmartAction action) => action.Target is { Id: not SmartTargetType.None } ? action.Target : action.Source;

        /// <summary>What a script stored is what it found then.</summary>
        private SmartTarget? FromStored(SmartTarget? target, SmartActor self) =>
            target is { Id: SmartTargetType.Stored } && stored.TryGetValue((self, target.Params[0]), out var found) ? found : target;

        /// <summary>What a gameobject does with it is not compared.</summary>
        private async Task SendToGameObject(SmartAction action, ScriptRow place, SmartActor self, uint gameObject, TimeRange time)
        {
            var (events, _) = await library.EventsOf(new SmartScriptReference(gameObject, SmartScriptType.GameObject));
            if (!events.Any(e => IsDataOf(e, action)))
                TellNobodyWaits(action, place, self, $"the gameobject {gameObject}", time);
        }

        private static bool IsDataOf(SmartEvent e, SmartAction action) => e.Id == SmartEventType.DataSet && e.Params[0] == action.Params[0] && e.Params[1] == action.Params[1];

        private void TellNobodyWaits(SmartAction action, ScriptRow place, SmartActor self, string who, TimeRange time)
        {
            // (of the database: the C++ script of the other one can wait for it)
            if (scene.Origin == ScriptOrigin.Draft)
                scene.Failures.Add(new ScriptedFailure(place, time, $"{self.Entry}: sends the data {action.Params[0]} {action.Params[1]} to {who}",
                    "No event of its SmartScript waits for it: nothing happens"));
            else
                scene.Notes.Add($"{place.Script}, row {place.Row} sends the data {action.Params[0]} {action.Params[1]} to {who}, and no event of its SmartScript waits for it");
        }

        private async Task Summon(SmartActor summoner, uint entry, int? staysMs, TimeRange time, bool isOptional, int depth)
        {
            scene.Summons.Add(new ScriptedSummon(entry, time, staysMs));
            // (the scene began with its events)
            if (entry == cameWithSummoner && time.Min <= SceneBuilder.SameMomentMs)
            {
                cameWithSummoner = null;
                return;
            }
            foreach (var id in EventsOfSummons)
                await Start(new SmartActor(entry), id, _ => true, time, isOptional, depth);
            // the script does not tell how long the fight takes
            if (library.LifeOf(entry) is { } life)
                await Start(summoner, SmartEventType.SummonedUnitDies, e => e.Params[0] == 0 || e.Params[0] == entry, time.Later(life), isOptional, depth);
        }

        /// <summary>The main creature, when one of those which came with it can be the one that summons it.</summary>
        private uint? cameWithSummoner;

        /// <summary>The spell which brings the main creature brings these as well.</summary>
        /// <param name="main">it runs its events already</param>
        /// <param name="entries">the others</param>
        public async Task AppearTogether(uint main, IReadOnlyCollection<uint> entries)
        {
            cameWithSummoner = main;
            foreach (var entry in entries)
                if (scene.Summons.All(s => s.Entry != entry))
                    foreach (var id in EventsOfSummons)
                        await Start(new SmartActor(entry), id, _ => true, default, false, 0);
            cameWithSummoner = null;
        }

        /// <summary>What runs when a summon appears.</summary>
        private static readonly SmartEventType[] EventsOfSummons = [SmartEventType.AiInit, SmartEventType.Respawn, SmartEventType.Reset, SmartEventType.JustSummoned, SmartEventType.JustCreated];

        /// <returns>the events which were started</returns>
        private async Task<IReadOnlyList<int>> Start(SmartActor actor, SmartEventType id, Func<SmartEvent, bool> isIt, TimeRange time, bool isOptional, int depth)
        {
            if (actor.Entry == 0)
                return [];
            var started = new List<int>();
            var (events, entryOrGuid) = await library.EventsOf(actor);
            Dictionary<int, DeadEventReason>? dead = null;
            for (int i = 0; i < events.Count; ++i)
                if (events[i].Id == id && isIt(events[i]))
                {
                    dead ??= await library.DeadEventsOf(events);
                    if (dead.TryGetValue(i, out var reason))
                    {
                        scene.Notes.Add($"Event {i} of {entryOrGuid} would go on with the scene. {reason.Describe()}");
                        continue;
                    }
                    if (SmartScriptReader.LimitsOf(events[i]) is { } limits)
                        scene.Notes.Add($"Event {i} of {entryOrGuid} {limits}");
                    started.Add(i);
                    // (it can be another creature of the entry than the one which is gone)
                    var wasGone = goneAt.Remove(actor, out var gone);
                    await Add(events[i], ScriptedScene.NameOfCreature(entryOrGuid), i, actor, time, isOptional, depth + 1);
                    if (wasGone)
                        goneAt[actor] = gone;
                    else
                        goneAt.Remove(actor);
                }
            return started;
        }
    }
}
