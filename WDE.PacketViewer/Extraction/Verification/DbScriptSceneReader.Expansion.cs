using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Drafts.Models;
using WDE.PacketViewer.Extraction.Extractors;

namespace WDE.PacketViewer.Extraction.Verification;

public partial class DbScriptSceneReader
{
    /// <summary>Writes the rows of a script and of the relays it starts on one line of time.</summary>
    private sealed partial class Expansion(DbScriptSceneReader reader, ScriptedScene scene, IReadOnlyDictionary<DbScriptReference, IReadOnlyList<DbScriptRow>> drafts,
        ScriptDrafts allDrafts, IDbcSpellService? spells, SpellHits hits, ActorPlaces? seen, uint mainEntry, IReadOnlyList<SceneStep> steps)
    {
        private readonly SeenWays ways = new(steps);
        /// <summary>It is there already.</summary>
        private const float SamePlaceYards = 1;

        private readonly Dictionary<Actor, bool> runs = new();
        private readonly Dictionary<Actor, ScenePosition> places = new();
        /// <summary>When they despawned for sure.</summary>
        private readonly Dictionary<Actor, long> gone = new();

        /// <summary>How many of the scripts exist.</summary>
        public int Scripts { get; private set; }

        public HashSet<DbScriptReference> Started { get; } = new();

        public HashSet<DbScriptReference> NotFound { get; } = new();

        /// <summary>False = there are other drafts which should start it, but do not.</summary>
        public bool IsStarted { get; private set; } = true;

        /// <summary>The events of the spawn and the first run of the timers, one after another.</summary>
        public async Task AddSpawn(IReadOnlyList<EventAiEvent> events, IReadOnlyDictionary<int, DeadEventReason> dead, Actor actor, Actor summoner)
        {
            for (int i = 0; i < events.Count; ++i)
            {
                var e = events[i];
                if (e.Id is not (EventAiEventType.Spawned or EventAiEventType.TimerOutOfCombat or EventAiEventType.Timer) || dead.ContainsKey(i))
                    continue;
                AddChance(i, e);
                var time = e.Id == EventAiEventType.Spawned ? default : TimeOf(e);
                var isOptional = (e.Chance ?? EventAiEvent.Always) < EventAiEvent.Always || e.PhaseMask is not (null or 0) || e.Flags?.HasFlag(EventAiEventFlags.RandomAction) == true;
                var isRepeated = ScriptedStart.Of(e) is { Repeats: true };
                var actions = e.Actions ?? [];
                for (int a = 0; a < actions.Count; ++a)
                    await AddAction(actions[a], new ScriptedStep { Place = new ScriptRow(scene.Name, i, a), Entry = actor.Entry, Runner = actor.Entry,
                        Time = time, IsOptional = isOptional, IsRepeated = isRepeated, Kind = default }, actor, summoner, 0);
            }
        }

        /// <returns>how long after the spawn. null = something else starts it, or it comes again and again: a fight can be in between</returns>
        private static TimeRange? FirstRunOf(EventAiEvent e) => e.Id switch
        {
            EventAiEventType.Spawned => default(TimeRange),
            EventAiEventType.TimerOutOfCombat or EventAiEventType.Timer when ScriptedStart.Of(e) is not { Repeats: true } => TimeOf(e),
            _ => null
        };

        private static TimeRange TimeOf(EventAiEvent timer) => new((int)timer.Params[0], (int)Math.Max(timer.Params[0], timer.Params[1]));

        /// <summary>It does what its EventAI does when it spawns.</summary>
        private async Task Summon(Actor summoner, uint entry, int? staysMs, TimeRange time, bool isOptional, int depth)
        {
            scene.Summons.Add(new ScriptedSummon(entry, time, staysMs));
            if (depth >= MaxDepth)
                return;
            var ai = await reader.ReadEvents(entry, allDrafts);
            var dead = EventAiScriptReader.DeadEventsOf(ai.Events).Select(e => e.Index).ToHashSet();
            foreach (var (i, e) in ai.Events.Index())
                if (!dead.Contains(i) && FirstRunOf(e) is { } after && (staysMs == null || after.Min < staysMs))
                    await Run(i, e, new Actor(entry), summoner, time.Later(after), isOptional, depth);
            // the script does not tell how long the fight takes
            if (seen?.LifeOf(entry) is { } life)
                await Die(new Actor(entry), summoner, ai.Events, time.Later(life), isOptional, depth);
        }

        /// <summary>Its summoner goes on: with its own event, or when the dead one tells it.</summary>
        private async Task Die(Actor dead, Actor summoner, IReadOnlyList<EventAiEvent> events, TimeRange time, bool isOptional, int depth)
        {
            var signals = events.Where(e => e.Id == EventAiEventType.Death).SelectMany(e => e.Actions ?? []).Where(a => a.Id == EventAiActionType.SendAiEvent).Select(a => a.Params[0]).ToHashSet();
            var ai = await reader.ReadEvents(summoner.Entry, allDrafts);
            foreach (var (i, e) in ai.Events.Index())
                if (e.Id == EventAiEventType.SummonedDies && (e.Params[0] == 0 || e.Params[0] == dead.Entry)
                    || e.Id == EventAiEventType.ReceiveAiEvent && signals.Contains(e.Params[0]) && (e.Params[1] == 0 || e.Params[1] == dead.Entry))
                    await Run(i, e, summoner, e.Id == EventAiEventType.SummonedDies ? dead : default, time, isOptional, depth);
        }

        /// <summary>An event happens to the actor.</summary>
        /// <param name="index">of the event in its EventAI</param>
        /// <param name="e">the event</param>
        /// <param name="actor">whose event it is</param>
        /// <param name="other">who made it happen</param>
        /// <param name="time">when</param>
        /// <param name="isOptional">it does not have to happen</param>
        /// <param name="depth">of the scripts which started each other</param>
        /// <param name="sender">of an AI event</param>
        private async Task Run(int index, EventAiEvent e, Actor actor, Actor other, TimeRange time, bool isOptional, int depth, Actor sender = default)
        {
            foreach (var (a, action) in (e.Actions ?? []).Index())
                await AddAction(action, new ScriptedStep
                {
                    Place = new ScriptRow(ScriptedScene.NameOfCreature(actor.Entry), index, a), Entry = actor.Entry, Runner = actor.Entry, Time = time, Kind = default,
                    IsOptional = isOptional || e.Chance is < EventAiEvent.Always || e.PhaseMask is not (null or 0)
                }, actor, other, depth + 1, sender);
        }

        /// <summary>With a radius all actors around hear it, else only the target. What is sent to a player comes back to the sender.</summary>
        private async Task SendAiEvent(long type, bool isAround, Actor sender, Actor target, TimeRange time, bool isOptional, int depth)
        {
            if (depth >= MaxDepth)
                return;
            var receivers = isAround ? steps.Select(s => s.Entry).Append(mainEntry).Where(entry => entry != 0 && entry != sender.Entry).Distinct().Select(entry => new Actor(entry))
                : [target.Entry != 0 ? target : sender];
            foreach (var receiver in receivers.Where(r => r.Entry != 0).ToList())
            {
                var ai = await reader.ReadEvents(receiver.Entry, allDrafts);
                var dead = EventAiScriptReader.DeadEventsOf(ai.Events).Select(e => e.Index).ToHashSet();
                foreach (var (i, e) in ai.Events.Index())
                    if (e.Id == EventAiEventType.ReceiveAiEvent && e.Params[0] == type && (e.Params[1] == 0 || e.Params[1] == sender.Entry) && !dead.Contains(i))
                        await Run(i, e, receiver, isAround || target.Entry == 0 ? target : default, time, isOptional, depth, sender);
            }
        }

        /// <summary>The ones which it hit in the sniff, or else the target of the script.</summary>
        private async Task Hit(Actor caster, Actor target, uint spell, TimeRange time, bool isOptional, int depth)
        {
            var seen = hits.By(caster.Entry, spell).ToList();
            if (seen.Count == 0 || seen.Contains(target.Entry) && target != caster)
                await HitBy(target, caster, spell, time, isOptional, depth);
            else
                foreach (var entry in seen)
                    await HitBy(entry == caster.Entry ? caster : new Actor(entry), caster, spell, time, isOptional, depth);
        }

        /// <summary>The one which is hit does what its EventAI does then.</summary>
        private async Task HitBy(Actor actor, Actor caster, uint spell, TimeRange time, bool isOptional, int depth)
        {
            if (actor.Entry == 0 || depth >= MaxDepth)
                return;
            var ai = await reader.ReadEvents(actor.Entry, allDrafts);
            var dead = EventAiScriptReader.DeadEventsOf(ai.Events).Select(e => e.Index).ToHashSet();
            time = time.Later(spells.CastTimeOf(spell));
            for (int i = 0; i < ai.Events.Count; ++i)
                if (ai.Events[i] is { Id: EventAiEventType.SpellHit } e && e.Params[0] == spell && !dead.Contains(i))
                    await Run(i, e, actor, caster, time, isOptional, depth);
        }

        private async Task SummonBySpell(Actor caster, uint spell, TimeRange time, bool isOptional, int depth)
        {
            foreach (var creature in spells?.SummonedBy(spell).Distinct() ?? [])
                await Summon(caster, creature, null, time, isOptional, depth);
        }

        /// <summary>One play of a scene can't tell the chance.</summary>
        private void AddChance(int index, EventAiEvent e)
        {
            if (e.Chance is > 0 and < EventAiEvent.Always and var chance)
                scene.Notes.Add($"Event {index} of the creature runs only in {chance}% of the cases, the scene can't tell if that is right");
            if (EventAiScriptReader.IsOfDifficulty(e))
                scene.Notes.Add($"Event {index} of the creature {EventAiScriptReader.OnlyInDifficulties}");
        }

        /// <summary>Which event of the main actor starts the relay.</summary>
        public async Task FindStart(long relay, IReadOnlyList<EventAiEvent> events, IReadOnlyDictionary<int, DeadEventReason> dead, bool hasOtherDrafts)
        {
            var starting = new List<int>();
            for (int i = 0; i < events.Count; ++i)
                foreach (var action in events[i].Actions ?? [])
                    if ((await reader.executor.RelaysOf(allDrafts, action)).Contains(relay))
                    {
                        starting.Add(i);
                        break;
                    }
            if (starting.Count == 0 && hasOtherDrafts)
            {
                IsStarted = false;
                scene.Notes.Add($"None of the drafts starts {scene.Name}");
            }
            if (starting.Count == 0)
                return;
            if (starting.All(dead.ContainsKey))
            {
                scene.NeverStarts = $"Event {starting[0]} of the creature starts it. {dead[starting[0]].Describe()}";
                return;
            }
            foreach (var index in starting)
                AddChance(index, events[index]);
            scene.StartsSometimes = starting.All(index => events[index].Chance is < EventAiEvent.Always);
            if (starting.Where(i => !dead.ContainsKey(i)).Select(i => ScriptedTrigger.Of(events[i])).Distinct().ToList() is [{ } only])
            {
                scene.Trigger = only;
                await AddSameMoment(only, events, dead);
            }
            else if (starting.Where(i => !dead.ContainsKey(i)).ToList() is [var single])
                scene.Start = ScriptedStart.Of(events[single]);
        }

        /// <summary>When a spell hits the creature, or its health gets low, all of its events for it run: what they do comes together with the relay.</summary>
        private async Task AddSameMoment(ScriptedTrigger trigger, IReadOnlyList<EventAiEvent> events, IReadOnlyDictionary<int, DeadEventReason> dead)
        {
            if (trigger.Kind is not (SceneTriggerKind.UseItem or SceneTriggerKind.LowHealth))
                return;
            var actor = new Actor(mainEntry);
            for (int i = 0; i < events.Count; ++i)
            {
                if (dead.ContainsKey(i) || ScriptedTrigger.Of(events[i]) is not { } own || (own.Kind, own.Id, own.HealthPct) != (trigger.Kind, trigger.Id, trigger.HealthPct))
                    continue;
                var isOptional = events[i].Chance is < EventAiEvent.Always || events[i].PhaseMask is > 0 || events[i].Flags?.HasFlag(EventAiEventFlags.RandomAction) == true;
                foreach (var (a, action) in (events[i].Actions ?? []).Index())
                    if (action.Id != EventAiActionType.StartRelayScript)
                        await AddAction(action, new ScriptedStep
                        {
                            Place = new ScriptRow(ScriptedScene.NameOfCreature(mainEntry), i, a), Entry = mainEntry, Runner = mainEntry, Time = default,
                            Kind = default, IsOptional = isOptional, IsByAnother = false
                        }, actor, default, 0);
            }
        }

        /// <summary>The other one made the event happen, or summoned the actor. The sender is the one of an AI event.</summary>
        private async Task AddAction(EventAiAction action, ScriptedStep step, Actor actor, Actor other, int depth, Actor sender = default)
        {
            switch (action.Id)
            {
                case EventAiActionType.Text or EventAiActionType.TextOfTemplate:
                    var texts = new List<string>();
                    foreach (var id in await reader.executor.TextIdsOf(allDrafts, action))
                        texts.AddRange(await reader.database.TextsOf(id));
                    if (texts.Count > 0)
                        scene.Steps.Add(step with { Kind = SceneStepKind.Talk, Texts = texts });
                    break;
                case EventAiActionType.Emote or EventAiActionType.RandomEmote:
                    scene.Steps.Add(step with { Kind = SceneStepKind.Emote, Ids = [.. action.Params.Where(p => p != 0).Select(p => (uint)p).Distinct()] });
                    break;
                case EventAiActionType.KillCredit:
                    scene.Steps.Add(step with { Kind = SceneStepKind.KillCredit, Ids = [(uint)action.Params[0]] });
                    break;
                case EventAiActionType.QuestEvent or EventAiActionType.QuestEventForAll:
                    scene.Steps.Add(step with { Kind = SceneStepKind.CompleteQuest, Ids = [(uint)action.Params[0]] });
                    break;
                case EventAiActionType.Despawn:
                    scene.Steps.Add(step with { Kind = SceneStepKind.Despawn, Time = step.Time.Later((int)action.Params[0]) });
                    break;
                case EventAiActionType.StartAttack:
                    scene.Steps.Add(step with { Kind = SceneStepKind.Attack });
                    break;
                case EventAiActionType.Cast:
                    scene.Steps.Add(step with { Kind = SceneStepKind.Cast, Ids = [(uint)action.Params[0]], OnSelf = (EventAiTarget)action.Params[1] == EventAiTarget.Self });
                    await SummonBySpell(actor, (uint)action.Params[0], step.Time, step.IsOptional, depth);
                    if ((EventAiTarget)action.Params[1] == EventAiTarget.Self)
                        await Hit(actor, actor, (uint)action.Params[0], step.Time, step.IsOptional, depth);
                    break;
                case EventAiActionType.SendAiEvent:
                    await SendAiEvent(action.Params[0], true, actor, (EventAiTarget)action.Params[2] switch
                    {
                        EventAiTarget.Self => actor,
                        EventAiTarget.Invoker or EventAiTarget.Spawner => other,
                        EventAiTarget.EventSender => sender,
                        _ => default
                    }, step.Time, step.IsOptional, depth);
                    break;
                case EventAiActionType.StartRelayScript:
                    var relays = await reader.executor.RelaysOf(allDrafts, action);
                    var actors = Actors.OfRelay((EventAiTarget)action.Params[1], actor, other, sender);
                    foreach (var relay in relays)
                        await Add(new DbScriptReference(DbScriptTable.Relay, relay), actors, step.Time, step.IsOptional || relays.Count > 1, depth + 1);
                    break;
            }
        }

        /// <summary>The source goes along a path once, with the scripts and the pauses of its points. Speed 0 = the one of the creature.</summary>
        public async Task Follow(CreaturePath path, Actors actors, TimeRange start, bool isOptional, int depth, float? splineSpeed = null)
        {
            var actor = actors.Source;
            var points = path.Read(allDrafts) is { Count: > 0 } drafted ? drafted : await path.Read(reader.executor);
            if (points.Count == 0)
            {
                scene.Notes.Add($"{path} does not exist");
                return;
            }
            scene.Notes.Add($"The times on {path} are computed from the distances and the speed");
            var template = await reader.database.GetCreatureTemplate(actor.Entry);
            if (!places.ContainsKey(actor))
            {
                if (await PathTravel.StartOf(reader.database, seen, actor.Entry, points[0].Position) is { } spawn)
                    places[actor] = spawn;
                else
                    scene.Notes.Add($"Where {actor.Entry} comes from is not known, it starts at the first point of the path");
            }
            var time = start;
            var leaves = start;
            var route = new List<ScenePosition>();
            var speed = splineSpeed ?? 0;
            for (int i = 0; i < points.Count; ++i)
            {
                var point = points[i];
                if (places.TryGetValue(actor, out var from) && from.DistanceTo(point.Position) is > SamePlaceYards and var distance)
                {
                    var isRunning = runs.GetValueOrDefault(actor);
                    if (route.Count == 0)
                    {
                        leaves = time;
                        route.Add(from);
                    }
                    route.Add(point.Position);
                    var travel = PathTravel.TimeOf(distance, speed > 0 ? speed : PathTravel.SpeedOf(isRunning, template));
                    time = time.Later(travel);
                    scene.Travels.Add(new EstimatedTravel(time, travel.Length));
                    // it goes without a stop to where it stops, a spline goes on while the scripts of its points run
                    if (point.WaitMs != 0 || point.Script != 0 && splineSpeed == null || i == points.Count - 1)
                    {
                        scene.Steps.Add(new ScriptedStep
                        {
                            Place = new ScriptRow(path.ToString(), i), Kind = SceneStepKind.Move, Entry = actor.Entry, Time = leaves, Position = point.Position,
                            Runs = isRunning, IsOptional = isOptional,
                            Route = route, Arrival = time, Speed = speed > 0 ? speed : null, IsByAnother = IsByAnother(actor)
                        });
                        route = [];
                    }
                }
                places[actor] = point.Position;
                if (point.Script != 0)
                    await Add(new DbScriptReference(DbScriptTable.CreatureMovement, point.Script), actors, time, isOptional, depth + 1);
                time = time.Later(point.WaitMs);
            }
        }
    }
}
