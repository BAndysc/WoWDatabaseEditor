using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.Common.Services.Mcp;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Extraction.Drafts.Models;

namespace WDE.PacketViewer.Extraction.Verification;

[AutoRegister]
[SingleInstance]
[RequiresCore("TrinityWrath", "TrinityMaster", "TrinityCata", "Azeroth")]
public class SmartScriptSceneReader : ISniffSceneReader
{
    /// <summary>Creatures can signal each other for ever.</summary>
    private const int MaxDepth = 20;
    /// <summary>Random lists can start each other in many ways.</summary>
    private const int MaxSteps = 500;
    /// <summary>Paths can start each other for ever.</summary>
    private const int MaxPaths = 50;
    private const int Always = 100;

    private readonly IDatabaseProvider database;
    private readonly IMcpToolCaller tools;
    private readonly ISmartScriptDialect dialect;

    public SmartScriptSceneReader(IDatabaseProvider database, IMcpToolCaller tools, ISmartScriptDialect dialect)
    {
        this.dialect = dialect;
        this.database = database;
        this.tools = tools;
    }

    public async Task<IReadOnlyList<ScriptedScene>> Read(SceneScripts scripts, SceneContent content)
    {
        if (scripts.DbScript != null)
            throw new McpToolException("This core has no dbscripts: use smartScript");
        var library = new Library(this, scripts.Drafts, content.Spells, content.Hits, content.MainEntry);
        var reference = scripts.SmartScript ?? new SmartSceneReference(content.MainEntry, SmartScriptType.Creature);
        var (events, origin) = await library.EventsOf(new SmartScriptReference(reference.EntryOrGuid, reference.ScriptType));
        if (scripts.SmartScript != null && events.Count == 0)
            throw new McpToolException($"There is no SmartScript {reference.ScriptType} {reference.EntryOrGuid}");
        if (reference.Event is { } index && (index < 0 || index >= events.Count))
            throw new McpToolException($"The script has only {events.Count} events, the first one is 0");

        var main = new SmartActor(content.MainEntry, reference is { ScriptType: SmartScriptType.Creature, EntryOrGuid: < 0 } ? (uint)-reference.EntryOrGuid : null);
        var scenes = new List<ScriptedScene>();
        // the ones which another event starts are a part of its scene
        var sceneOf = new Dictionary<int, ScriptedScene>();
        var startedEvents = new HashSet<int>();
        // the rows of a timed list are one scene
        if (reference is { ScriptType: SmartScriptType.TimedActionList, Event: null })
        {
            var scene = new ScriptedScene { Name = $"{reference.ScriptType} {reference.EntryOrGuid}", Origin = origin };
            var expansion = new Expansion(library, scene);
            await expansion.AddTimedList(reference.EntryOrGuid, main, default, false, 0);
            await expansion.FollowPaths();
            scenes.Add(scene);
        }
        else
        {
            var dead = reference.ScriptType == SmartScriptType.Creature ? await library.DeadEventsOf(events) : new Dictionary<int, DeadEventReason>();
            for (int i = 0; i < events.Count; ++i)
            {
                if (reference.Event.HasValue && reference.Event != i)
                    continue;
                var scene = new ScriptedScene { Name = $"{reference.ScriptType} {reference.EntryOrGuid} event {i}", Origin = origin,
                    Trigger = ScriptedTrigger.Of(events[i], reference), Start = ScriptedStart.Of(events[i]),
                    NeverStarts = dead.TryGetValue(i, out var reason) ? reason.Describe() : TwinOf(events, i)?.Why };
                for (int other = i + 1; other < events.Count; ++other)
                    if (!dead.ContainsKey(other) && TwinOf(events, other)?.First == i)
                        scene.Notes.Add($"Event {other} is started by the same: remove it, or make one event of both");
                if (scene.Trigger is { Kind: SceneTriggerKind.QuestAccept or SceneTriggerKind.QuestReward or SceneTriggerKind.GossipSelect
                    or SceneTriggerKind.SpellClick } trigger && scene.NeverStarts == null &&
                    Enumerable.Range(0, events.Count).Where(other => other != i && !dead.ContainsKey(other) && TwinOf(events, other) == null && TwinOf(events, i) == null &&
                                                                     ScriptedTrigger.Of(events[other], reference) is { } same
                                                                         && (same.Kind, same.Id, same.Option) == (trigger.Kind, trigger.Id, trigger.Option))
                                                                         .ToList() is { Count: > 0 } together)
                    scene.Notes.Add($"Event {string.Join(", ", together)} is started by the same, too: both happen. Check that this is wanted, e.g. that they don't say nearly the same");
                scene.StartsSometimes = events[i].Chance is < Always || SmartScriptReader.LimitsOf(events[i]) != null;
                if (events[i].Chance is { } chance and < Always)
                    scene.Notes.Add($"The event starts it only with a chance of {chance}%");
                if (SmartScriptReader.LimitsOf(events[i]) is { } limits)
                    scene.Notes.Add($"The event {limits}");
                if (events[i] is { Flags: { } flags, Id: SmartEventType.AcceptedQuest or SmartEventType.RewardQuest or SmartEventType.GossipSelect
                    or SmartEventType.GossipHello or SmartEventType.SpellClick or SmartEventType.SpellHit or SmartEventType.DataSet } &&
                    flags.HasFlag(SmartEventFlags.NotRepeatable))
                    scene.Notes.Add("The event is not repeatable: only the first player gets the scene, until the creature respawns or resets after a fight");
                if (scene.Trigger is { Kind: SceneTriggerKind.QuestAccept or SceneTriggerKind.QuestReward, RestMs: > LongCooldownMs and var rest })
                    scene.Notes.Add($"The event has a cooldown of {rest / 1000} s: other players don't get the scene in that time");
                var expansion = new Expansion(library, scene) { IsInPeace = content.NeverFights
                    || events[i].Id is SmartEventType.AcceptedQuest or SmartEventType.RewardQuest or SmartEventType.GossipSelect or SmartEventType.GossipHello };
                await expansion.Add(events[i], $"{reference.ScriptType} {reference.EntryOrGuid}", i, main, default, false, 0);
                await expansion.FollowPaths();
                scenes.Add(scene);
                if (expansion.EventsOfPaths.TryGetValue(main, out var started))
                    startedEvents.UnionWith(started);
                sceneOf[i] = scene;
            }
        }
        foreach (var i in startedEvents)
            if (sceneOf.TryGetValue(i, out var ofPath))
                scenes.Remove(ofPath);
        return scenes.Where(s => s.Steps.Count > 0 || s.IsBroken).ToList();
    }

    /// <summary>A shorter one is not told.</summary>
    private const int LongCooldownMs = 30_000;

    /// <summary>Why an event should not be there next to an earlier one.</summary>
    private readonly record struct Twin(int First, string Why);

    private static Twin? TwinOf(IReadOnlyList<SmartEvent> events, int index) => RefusedAfter(events, index) ?? SameAs(events, index);

    /// <summary>A creature runs one timed list at a time: when the same thing starts two events, the list of the second one is refused.</summary>
    private static Twin? RefusedAfter(IReadOnlyList<SmartEvent> events, int index)
    {
        if (ListOf(events[index]) is not { CanReplace: false })
            return null;
        for (int i = 0; i < index; ++i)
            if (events[i].Id == events[index].Id && events[i].Params == events[index].Params && events[i].Chance is null or Always && SmartScriptReader.LimitsOf(events[i]) == null &&
                events[i].Phases is null or 0 && ListOf(events[i]) != null)
                return new Twin(i, $"Event {i} is started by the same and has a timed list, too: a creature runs one list at a time, the server refuses the second one. Make one list of both");
        return null;
    }

    /// <summary>The first event does the same already.</summary>
    private static Twin? SameAs(IReadOnlyList<SmartEvent> events, int index)
    {
        // (its list replaces the one of the first event)
        if (ListOf(events[index]) != null)
            return null;
        for (int i = 0; i < index; ++i)
            if (events[i] is { Phases: null or 0, Actions: { Count: > 0 } actions } && events[i].Id == events[index].Id
                && events[i].Params == events[index].Params && events[i].Chance is null or Always &&
                SmartScriptReader.LimitsOf(events[i]) == null && events[index].Actions is { } others && actions.SequenceEqual(others))
                return new Twin(i, $"Event {i} is started by the same and does the same: everything would happen twice");
        return null;
    }

    /// <param name="CanReplace">the one which runs already</param>
    private readonly record struct TimedList(bool CanReplace);

    /// <returns>null = the event starts no list</returns>
    private static TimedList? ListOf(SmartEvent e)
    {
        foreach (var action in e.Actions ?? [])
            if (action.Id == SmartActionType.BeginInlineActionList)
                return new TimedList(action.Params[1] != 0);
            else if (action.Id == SmartActionType.CallTimedActionList && action.Source is null or { Id: SmartTargetType.None or SmartTargetType.Self })
                return new TimedList(action.Params[2] != 0);
        return null;
    }

    /// <summary>The scripts and the texts, of the drafts before the ones of the editor.</summary>
    private sealed class Library(SmartScriptSceneReader reader, ScriptDrafts drafts, IDbcSpellService? spells, SpellHits hits, uint mainEntry)
    {
        /// <returns>null = it has another entry than the creature with the script, or it can be any spawn</returns>
        public bool? IsByAnother(SmartActor actor) => actor.Entry == mainEntry && (actor.IsAnother || actor.Spawn == null) ? actor.IsAnother : null;

        /// <summary>The ones which it hit in the sniff, when the script doesn't name them.</summary>
        public IEnumerable<SmartActor> HitBy(uint caster, uint spell) => hits.By(caster, spell).Select(entry => new SmartActor(entry));

        public int CastTimeOf(uint spell) => spells.CastTimeOf(spell);

        public IEnumerable<uint> SummonedBy(uint spell) => spells?.SummonedBy(spell).Distinct() ?? [];

        private readonly Dictionary<SmartScriptReference, (IReadOnlyList<SmartEvent> events, ScriptOrigin origin)> scripts = new();
        private readonly Dictionary<uint, ILookup<long, string>> texts = new();

        public async Task<(IReadOnlyList<SmartEvent> events, ScriptOrigin origin)> EventsOf(SmartScriptReference script)
        {
            if (scripts.TryGetValue(script, out var known))
                return known;
            if (drafts.Of<SmartScriptDraft>(ScriptTools.SmartScriptUpdate).FirstOrDefault(d => d.EntryOrGuid == script.EntryOrGuid && d.ScriptType == script.ScriptType) is { } draft)
                return scripts[script] = (draft.Script.Events, ScriptOrigin.Draft);
            var current = await reader.tools.TryRead<SmartScriptContent>(ScriptTools.SmartScriptGet, script);
            return scripts[script] = (current?.Events ?? [], current?.FromOpenDocument == true ? ScriptOrigin.OpenDocument : ScriptOrigin.Database);
        }

        /// <param name="events">of the script of a creature</param>
        public async Task<Dictionary<int, DeadEventReason>> DeadEventsOf(IReadOnlyList<SmartEvent> events) =>
            SmartScriptReader.DeadEventsOf(events, await SmartScriptReader.ActionsOfLists(events,
                async list => (await EventsOf(new SmartScriptReference(list, SmartScriptType.TimedActionList))).events))
                .ToDictionary(e => e.Index, e => e.Reason);

        public JumpSpeed? SpeedOfJump(SmartAction jump) => reader.dialect.SpeedOfJump(jump.Params);
        public bool? RunsOnPath(SmartAction start) => reader.dialect.RunsOnPath(start.Params);

        /// <summary>A spawn can have its own script instead of the one of its entry.</summary>
        public async Task<(IReadOnlyList<SmartEvent> events, long entryOrGuid)> EventsOf(SmartActor actor)
        {
            if (actor.Spawn is { } guid && (await EventsOf(new SmartScriptReference(-(long)guid, SmartScriptType.Creature))).events is { Count: > 0 } own)
                return (own, -(long)guid);
            return ((await EventsOf(new SmartScriptReference(actor.Entry, SmartScriptType.Creature))).events, actor.Entry);
        }

        public async Task<IReadOnlyList<SmartPathPoint>> PathOf(uint path) =>
            reader.dialect.PathOf(drafts, path) is { Count: > 0 } drafted ? drafted : await reader.dialect.PathOf(reader.database, path);
        public async Task<IReadOnlyList<SmartPathPoint>> MovementPathOf(uint path) =>
            reader.dialect.MovementPathOf(drafts, path) is { Count: > 0 } drafted ? drafted : await reader.dialect.MovementPathOf(reader.database, path);
        public Task<ScenePosition?> SpawnOf(uint entry, ScenePosition firstPoint) => PathTravel.SpawnOf(reader.database, entry, firstPoint);
        public Task<ICreatureTemplate?> TemplateOf(uint entry) => reader.database.GetCreatureTemplate(entry);

        public async Task<IReadOnlyList<string>> TextsOf(uint entry, long group)
        {
            if (!texts.TryGetValue(entry, out var groups))
                groups = texts[entry] = await SmartTexts.Of(reader.database, entry, drafts);
            return groups[group].ToList();
        }
    }

    /// <summary>Writes the actions of an event, and of everything it starts, on one line of time.</summary>
    private sealed class Expansion(Library library, ScriptedScene scene)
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
        }

        private readonly Dictionary<SmartActor, bool> runs = new();
        /// <summary>Where they are, as far as it is known without the walks which are not followed yet.</summary>
        private readonly Dictionary<SmartActor, ScenePosition> places = new();
        private readonly Dictionary<SmartActor, ScenePosition> endsOfWalks = new();
        private readonly Dictionary<SmartActor, Walk> walks = new();
        private readonly Queue<Walk> newWalks = new();
        /// <summary>What each script stored, by the id.</summary>
        private readonly Dictionary<(SmartActor Of, long Id), SmartTarget> stored = new();
        /// <summary>The one whose points are visited now.</summary>
        private Walk? current;
        /// <summary>When the last timed list of each creature ends.</summary>
        private readonly Dictionary<SmartActor, TimeRange> busyUntil = new();
        private LostReason lost;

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
                ?? await library.SpawnOf(walk.Actor.Entry, points[0].Position) ?? points[0].Position;
            var (reached, ended) = walk.IsEscort ? (SmartEventType.WaypointReached, SmartEventType.WaypointEnded) : (SmartEventType.MovementPathReached, SmartEventType.MovementPathEnded);
            var leaves = walk.GoesAt;
            var time = leaves;
            var route = new List<ScenePosition> { from };
            for (int i = 0; i < points.Count; ++i)
            {
                var point = points[i];
                var isRunning = point.Runs ?? walk.Runs;
                time = time.Later(PathTravel.TimeOf(from.DistanceTo(point.Position), isRunning, template));
                from = places[walk.Actor] = endsOfWalks[walk.Actor] = point.Position;
                route.Add(from);
                walk.GoesAt = time;
                bool IsHere(SmartEvent e) => (e.Params[0] == 0 || e.Params[0] == point.Id) && (e.Params[1] == 0 || e.Params[1] == walk.Path);
                await StartOfPath(walk, reached, IsHere, time);
                if (i == points.Count - 1)
                    await StartOfPath(walk, ended, IsHere, time);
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
            var before = lost;
            isOptional |= e.Chance is < Always;
            var actions = e.Actions ?? [];
            for (int i = 0; i < actions.Count; ++i)
            {
                if (actions[i].Id == SmartActionType.After)
                    time = time.Later(new TimeRange((int)actions[i].Params[0], (int)actions[i].Params[1]));
                else if (actions[i].Id != SmartActionType.BeginInlineActionList)
                    await Add(actions[i], new ScriptRow(script, row, i), self, time, isOptional, depth);
                else if (IsInPeace && (SmartActionListTimer)actions[i].Params[0] == SmartActionListTimer.InCombat)
                    lost = LostReason.OnlyInFight;
            }
            lost = before;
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
            switch (action.Id)
            {
                case SmartActionType.CallTimedActionList when actor.Entry != 0:
                    await CallTimedList(action, actor, time, isOptional, depth);
                    return;
                case SmartActionType.CallRandomTimedActionList or SmartActionType.CallRandomRangeTimedActionList when actor.Entry != 0:
                    foreach (var list in action.RandomLists())
                        await AddTimedList(list, actor, time, true, depth + 1);
                    return;
                case SmartActionType.StoreTarget when ReceiverOf(action) is { } toStore:
                    stored[(self, action.Params[0])] = toStore;
                    return;
                case SmartActionType.SetData:
                    var receiver = ReceiverOf(action);
                    if (receiver.GameObjectOf() is { } gameObject)
                    {
                        await SendToGameObject(action, place, self, gameObject, time);
                        return;
                    }
                    var receivedBy = receiver.ActorOf(self);
                    if ((await Start(receivedBy, SmartEventType.DataSet, e => IsDataOf(e, action), time, isOptional, depth)).Count == 0)
                    {
                        var who = receivedBy.Entry == 0 ? "something which is no known creature" : receivedBy.Entry.ToString();
                        TellNobodyWaits(action, place, self, who, time);
                    }
                    return;
                case SmartActionType.CreateTimedEvent:
                    await Start(self, SmartEventType.TimedEventTriggered, e => e.Params[0] == action.Params[0],
                        time.Later(new TimeRange((int)action.Params[1], (int)action.Params[2])), isOptional || action.Params[5] is > 0 and < Always, depth);
                    return;
                case SmartActionType.TriggerTimedEvent:
                    await Start(self, SmartEventType.TimedEventTriggered, e => e.Params[0] == action.Params[0], time, isOptional, depth);
                    return;
                case SmartActionType.WaypointStart when actor.Entry != 0:
                    runs[actor] = library.RunsOnPath(action) ?? runs.GetValueOrDefault(actor);
                    if (action.Params[2] != 0)
                        scene.Notes.Add($"The path {action.Params[1]} is walked again and again, only the first time is compared");
                    newWalks.Enqueue(walks[actor] = new Walk { Actor = actor, Path = (uint)action.Params[1], IsEscort = true, Source = SmartPathSource.SmartAi,
                        IsOptional = isOptional, Runs = runs[actor], From = Leave(actor), GoesAt = time });
                    return;
                case SmartActionType.MovementPathStart when actor.Entry != 0:
                    newWalks.Enqueue(walks[actor] = new Walk
                    {
                        Actor = actor, Path = (uint)action.Params[0], IsEscort = false, Source = (SmartPathSource)action.Params[2], IsOptional = isOptional,
                        Runs = runs.GetValueOrDefault(actor), From = Leave(actor), GoesAt = time
                    });
                    return;
                case SmartActionType.WaypointPause when walks.TryGetValue(actor, out var walk):
                    walk.GoesAt = time.Later((int)action.Params[0]);
                    return;
                case SmartActionType.SetRun:
                    runs[actor] = action.Params[0] != 0;
                    if (current?.Actor == actor)
                        current.Runs = runs[actor];
                    return;
            }
            // the source is the one who gets it
            if (action.Id == SmartActionType.CallKilledMonster)
                actor = self;
            if (actor.Entry == 0)
                return;
            if (action.Id == SmartActionType.Talk && (await library.TextsOf(actor.Entry, action.Params[0])).Count == 0)
            {
                scene.Failures.Add(new ScriptedFailure(place, time, $"{actor.Entry}: Talk group {action.Params[0]}", "The group is not in creature_text: nothing is said"));
                return;
            }
            if (await Read(action, actor) is not { } step)
            {
                scene.Notes.Add($"Not compared: {action.Name ?? action.Id.ToString()}");
                return;
            }
            if (step is { Kind: SceneStepKind.Move or SceneStepKind.Jump, Position: { } position })
                places[actor] = position;
            if (step.Kind == SceneStepKind.Despawn)
                time = time.Later((int)action.Params[0]);
            var isForFighter = IsInPeace && step.Kind == SceneStepKind.KillCredit && action.Source is null
                or { Id: SmartTargetType.None or SmartTargetType.Self } && action.Target is null or { Id: SmartTargetType.None or SmartTargetType.Self };
            step = step with
            {
                Place = place, Time = time, IsOptional = isOptional || step.IsOptional, IsOfAll = action.Source.IsAllCreatures(), Runner = self.Entry,
                Lost = lost != LostReason.None ? lost : isForFighter ? LostReason.NoFighter : LostReason.None
            };
            scene.Steps.Add(step);
            if (action.Id == SmartActionType.SetNpcFlags)
                scene.Steps.Add(step with { Kind = SceneStepKind.RemoveNpcFlags, Ids = [~(uint)action.Params[0]], IsOptional = true });
            if (action.Id == SmartActionType.Talk && !isOptional)
                await Start(self, SmartEventType.TextOver, e => e.Params[0] == action.Params[0] && (e.Params[1] == 0 || e.Params[1] == actor.Entry),
                    time.Later((int)action.Params[1]), isOptional, depth);
            if (step is { Kind: SceneStepKind.Summon, Position: { } spawnedAt })
                places[new SmartActor(step.Ids[0])] = spawnedAt;
            if (step.Kind == SceneStepKind.Summon)
                await Summon(step.Ids[0], (SmartSummonType)action.Params[1] is >= SmartSummonType.TimedOrDeadDespawn and <= SmartSummonType.TimedDespawn
                    && action.Params[2] > 0 ? (int)action.Params[2] : null, time, isOptional, depth);
            else if (step.Kind == SceneStepKind.Cast)
            {
                foreach (var creature in library.SummonedBy(step.Ids[0]))
                    await Summon(creature, null, time, isOptional, depth);
                SmartActor[] hit = step.TargetEntry != null ? [action.Target.ActorOf(actor)] : [.. library.HitBy(actor.Entry, step.Ids[0])];
                if (hit.Length == 0 && step.OnSelf == true)
                    hit = [actor];
                foreach (var target in hit)
                    await Start(target, SmartEventType.SpellHit, e => e.Params[0] == step.Ids[0], time.Later(library.CastTimeOf(step.Ids[0])), isOptional, depth);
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

        private async Task Summon(uint entry, int? staysMs, TimeRange time, bool isOptional, int depth)
        {
            scene.Summons.Add(new ScriptedSummon(entry, time, staysMs));
            foreach (var id in EventsOfSummons)
                await Start(new SmartActor(entry), id, _ => true, time, isOptional, depth);
        }

        /// <summary>What runs when a summon appears.</summary>
        private static readonly SmartEventType[] EventsOfSummons = [SmartEventType.AiInit, SmartEventType.Respawn, SmartEventType.JustSummoned];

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
                    await Add(events[i], ScriptedScene.NameOfCreature(entryOrGuid), i, actor, time, isOptional, depth + 1);
                }
            return started;
        }

        private async Task<ScriptedStep?> Read(SmartAction action, SmartActor actor)
        {
            var step = new ScriptedStep { Place = default, Entry = actor.Entry, IsByAnother = library.IsByAnother(actor), Time = default, Kind = default };
            var id = (uint)action.Params[0];
            uint? on = action.Target is { Id: not (SmartTargetType.None or SmartTargetType.Self or SmartTargetType.Position) }
                && action.Target.ActorOf(actor) is { Entry: not 0 } creature ? creature.Entry : null;
            // the one who jumps can carry the place, or a target which is nobody
            var at = action.Target is { Id: SmartTargetType.Position } or { Id: SmartTargetType.None, X: not (null or 0) } ? action.Target
                : action.Source is { X: not (null or 0) } ? action.Source : null;
            ScenePosition? position = at == null ? null : new ScenePosition((float)(at.X ?? 0), (float)(at.Y ?? 0), (float)(at.Z ?? 0));
            switch (action.Id)
            {
                case SmartActionType.Talk:
                    return step with { Kind = SceneStepKind.Talk, Texts = await library.TextsOf(actor.Entry, action.Params[0]) };
                case SmartActionType.Emote:
                    return step with { Kind = SceneStepKind.Emote, Ids = [id] };
                case SmartActionType.RandomEmote:
                    return step with { Kind = SceneStepKind.Emote, Ids = [.. action.Params.Where(p => p != 0).Select(p => (uint)p).Distinct()] };
                case SmartActionType.SetEmoteState:
                    return step with { Kind = SceneStepKind.EmoteState, Ids = [id] };
                case SmartActionType.Sound:
                    return step with { Kind = SceneStepKind.Sound, Ids = [id] };
                case SmartActionType.PlayAnimKit when (SmartAnimKitType)action.Params[1] is SmartAnimKitType.OneShot or SmartAnimKitType.Ai:
                    return step with { Kind = (SmartAnimKitType)action.Params[1] == SmartAnimKitType.OneShot ? SceneStepKind.AnimKit : SceneStepKind.AnimKitState, Ids = [id] };
                case SmartActionType.Cast or SmartActionType.SelfCast or SmartActionType.CrossCast or SmartActionType.InvokerCast:
                    return step with
                    {
                        Kind = SceneStepKind.Cast, Ids = [id], TargetEntry = on,
                        OnSelf = action.Id == SmartActionType.SelfCast || action.Id == SmartActionType.Cast
                            && action.Source is null or { Id: SmartTargetType.None or SmartTargetType.Self } && action.Target is { Id: SmartTargetType.Self }
                            ? true : null
                    };
                case SmartActionType.Summon when position.HasValue:
                    return step with { Kind = SceneStepKind.Summon, Ids = [id], Position = position, Orientation = at!.O is not (null or 0) and var facing ? (float)facing : null };
                case SmartActionType.MoveToPosition when position.HasValue:
                    return step with { Kind = SceneStepKind.Move, Position = position, Runs = runs.TryGetValue(actor, out var run) ? run : null,
                        Orientation = at!.O is not (null or 0) ? (float)at.O : null };
                case SmartActionType.Jump when position.HasValue:
                    return step with { Kind = SceneStepKind.Jump, Position = position, Jump = library.SpeedOfJump(action) };
                case SmartActionType.SetOrientation:
                    return step with
                    {
                        Kind = SceneStepKind.Turn, TargetEntry = on, Orientation = action.Target is { Id: SmartTargetType.Position, O: { } o } ? (float)o : null,
                        TurnsTo = action.Target?.Id switch
                        {
                            SmartTargetType.Self => TurnTo.Home,
                            SmartTargetType.Invoker or SmartTargetType.ClosestPlayer => TurnTo.Player,
                            _ => null
                        }
                    };
                // it stands up, or it is only before the next state
                case SmartActionType.RemoveUnitBytes1 when action.Params[1] == 0:
                    return step with { Kind = SceneStepKind.StandState, Ids = [0], IsOptional = true };
                case SmartActionType.SetUnitBytes1 when action.Params[1] == 0:
                    return step with { Kind = SceneStepKind.StandState, Ids = [id] };
                case SmartActionType.SetNpcFlags:
                    return step with { Kind = SceneStepKind.AddNpcFlags, Ids = [id], IsOptional = true };
                case SmartActionType.AddNpcFlags:
                    return step with { Kind = SceneStepKind.AddNpcFlags, Ids = [id] };
                case SmartActionType.RemoveNpcFlags:
                    return step with { Kind = SceneStepKind.RemoveNpcFlags, Ids = [id] };
                case SmartActionType.SetFaction:
                    return step with { Kind = SceneStepKind.Faction, Ids = [id] };
                case SmartActionType.CallKilledMonster:
                    return step with { Kind = SceneStepKind.KillCredit, Ids = [id] };
                case SmartActionType.AttackStart:
                    return step with { Kind = SceneStepKind.Attack, TargetEntry = on };
                case SmartActionType.Despawn:
                    return step with { Kind = SceneStepKind.Despawn };
                default:
                    return null;
            }
        }
    }
}
