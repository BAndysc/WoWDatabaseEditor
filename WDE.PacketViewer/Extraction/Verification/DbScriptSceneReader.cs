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
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Verification;

[AutoRegister]
[SingleInstance]
[RequiresCore("CMaNGOS-WoTLK", "CMaNGOS-TBC", "CMaNGOS-Classic")]
public class DbScriptSceneReader : ISniffSceneReader
{
    /// <summary>A relay can start itself again.</summary>
    private const int MaxDepth = 5;
    private const int MaxScripts = 20;

    /// <summary>Entry 0 = it is no creature, or not known. IsAnother = not the one with the script, but another one of its entry, null = not known.</summary>
    private readonly record struct Actor(uint Entry, long? Guid = null, bool IsGameObject = false, bool? IsAnother = false)
    {
        public static readonly Actor GameObject = new(0, null, true);

        public bool CanBePlayer => Entry == 0 && !IsGameObject;
    }

    /// <summary>AreSame = the source is the target. Two creatures of one entry are not.</summary>
    private readonly record struct Actors(Actor Source, Actor Target, bool AreSame)
    {
        public static Actors Alone(Actor actor) => new(actor, actor, true);

        /// <summary>The source of a relay is the target of the action which starts it, and the creature with the action is its target.</summary>
        /// <param name="target">of the action</param>
        /// <param name="self">the creature with the action</param>
        /// <param name="other">who made the event happen, or who summoned the creature</param>
        public static Actors OfRelay(EventAiTarget target, Actor self, Actor other) => target switch
        {
            EventAiTarget.Self => Alone(self),
            EventAiTarget.Invoker or EventAiTarget.EventTarget or EventAiTarget.Spawner => new Actors(other, self, false),
            _ => new Actors(default, self, false)
        };
    }

    /// <summary>Where a scene starts: a script, or a path of a creature with scripts at its points.</summary>
    private readonly record struct Root(DbScriptReference? Script, CreaturePath? Path);

    /// <summary>What the main actor does after its spawn, by EventAI.</summary>
    private readonly record struct SpawnScript(IReadOnlyList<EventAiEvent> Events, ScriptOrigin Origin);

    private readonly IDatabaseProvider database;
    private readonly IMySqlExecutor executor;
    private readonly IMcpToolCaller tools;
    private readonly ISniffScriptUsageProvider? usage;

    public DbScriptSceneReader(IDatabaseProvider database, IMySqlExecutor executor, IMcpToolCaller tools, IEnumerable<ISniffScriptUsageProvider> usage)
    {
        this.database = database;
        this.executor = executor;
        this.tools = tools;
        this.usage = usage.FirstOrDefault();
    }

    public async Task<IReadOnlyList<ScriptedScene>> Read(SceneScripts scripts, SceneContent content)
    {
        if (scripts.SmartScript != null)
            throw new McpToolException("This core has no SmartScript: use dbScript");
        var drafts = scripts.Drafts.Of<DbScriptDraft>(ScriptTools.DbScriptUpdate).ToDictionary(d => new DbScriptReference(d.Type, d.Id), d => d.Rows);
        var ai = await ReadEvents(content.MainEntry, scripts.Drafts);
        var summoner = new Actor(content.SummonerEntry ?? 0);
        var relayTargets = new Dictionary<long, EventAiTarget>();
        foreach (var action in ai.Events.SelectMany(e => e.Actions ?? []).Where(a => a.Id == EventAiActionType.StartRelayScript))
            foreach (var relay in await executor.RelaysOf(action))
                relayTargets.TryAdd(relay, (EventAiTarget)action.Params[1]);
        var roots = scripts.DbScript is { } wanted ? [new Root(wanted, null)] : await JoinPaths(drafts.Count > 0 ? NotStartedByOthers(drafts) : await Find(content, ai.Events), content.MainEntry);
        var dead = EventAiScriptReader.DeadEventsOf(ai.Events).ToDictionary(e => e.Index, e => e.Reason);
        var scenes = new List<ScriptedScene>();
        var startedAtSpawn = new HashSet<DbScriptReference>();
        // with drafts it is only asked for when one of them is the EventAI
        if (scripts.DbScript == null && (drafts.Count == 0 || ai.Origin == ScriptOrigin.Draft))
        {
            var scene = new ScriptedScene { Name = ScriptedScene.NameOfCreature(content.MainEntry), Origin = ai.Origin,
                // a timer is nothing which a sniff shows
                Trigger = ai.Events.Where((_, i) => !dead.ContainsKey(i)).Any(e => e.Id == EventAiEventType.Spawned)
                    && !ai.Events.Any(e => e.Id is EventAiEventType.TimerOutOfCombat or EventAiEventType.Timer) ? new ScriptedTrigger(SceneTriggerKind.Spawn) : null
            };
            var expansion = new Expansion(this, scene, drafts, scripts.Drafts, content.Spells, content.Hits, content.MainEntry);
            await expansion.AddSpawn(ai.Events, dead, new Actor(content.MainEntry), summoner);
            if (scene.Steps.Count > 0)
            {
                scenes.Add(scene);
                startedAtSpawn.UnionWith(expansion.Started);
            }
        }
        var lostNotes = new HashSet<string>();
        var notStarted = new HashSet<ScriptedScene>();
        var notFound = new HashSet<DbScriptReference>();
        foreach (var root in roots.Where(r => r.Script == null || !startedAtSpawn.Contains(r.Script)).Take(MaxScripts))
        {
            var isDraft = root.Script is { } script ? drafts.ContainsKey(script) : drafts.Count > 0;
            var scene = new ScriptedScene { Name = root.Path?.ToString() ?? NameOf(root.Script!), Origin = isDraft ? ScriptOrigin.Draft : ScriptOrigin.Database,
                Trigger = root.Script is { } started ? ScriptedTrigger.Of(started) : null };
            var expansion = new Expansion(this, scene, drafts, scripts.Drafts, content.Spells, content.Hits, content.MainEntry);
            // an event is mostly started by a player, and a movement script by the one on the path: the actor can be a buddy of them
            var actor = new Actor(content.MainEntry, IsAnother: root.Script is { Type: DbScriptTable.Event or DbScriptTable.CreatureMovement } ? null : false);
            if (root.Script is { Type: DbScriptTable.Relay, Id: var startedRelay })
                await expansion.FindStart(startedRelay, ai.Events, dead, drafts.Count > 1 || drafts.Count > 0 && ai.Origin == ScriptOrigin.Draft);
            else if (root.Script is { } used && UserOf(used.Type) is { } user && await FindUsers(user, used.Id, scripts.Drafts) is var users)
                (scene.Trigger, scene.NeverStarts) = users.Count > 0 ? (user.TriggerOf(users[0]), null) : (scene.Trigger, $"No row of {user.Table} has the {user.Column} {used.Id}");
            uint? otherGiver = null;
            if (root.Script is { Type: DbScriptTable.QuestStart or DbScriptTable.QuestEnd } && scene.Trigger is { Id: > 0 and var quest }
                && await FindOtherGiver(quest, root.Script.Type, content.MainEntry) is { } giver)
            {
                actor = new Actor(giver);
                otherGiver = giver;
            }
            if (root.Path is { } path)
                await expansion.Follow(path, actor, default, false, 0);
            else
                await expansion.Add(root.Script!, root.Script switch
                {
                    { Type: DbScriptTable.Relay, Id: var relay } when relayTargets.TryGetValue(relay, out var target) =>
                        Actors.OfRelay(target, actor, target == EventAiTarget.Spawner ? summoner : default),
                    // the player uses it
                    { Type: DbScriptTable.GoUse or DbScriptTable.GoTemplateUse } => new Actors(default, Actor.GameObject, false),
                    _ => new Actors(actor, default, false)
                }, default, false, 0);
            if (otherGiver is { } source && scene.Steps.Any(s => s.Entry == source))
                scene.Notes.Add($"The source of {scene.Name} is the one with the quest: {source}, not {content.MainEntry}. Steps of {content.MainEntry} need it as a buddy");
            if (!expansion.IsStarted)
                notStarted.Add(scene);
            if (isDraft)
                notFound.UnionWith(expansion.NotFound);
            if (scene.Steps.Count > 0)
                scenes.Add(scene);
            else if (isDraft && scripts.DbScript == null)
                lostNotes.UnionWith(scene.Notes);
            else if (scripts.DbScript != null)
                throw new McpToolException(expansion.Scripts == 0 ? $"{scene.Name} does not exist" : $"{scene.Name} has no steps which can be compared. {string.Join("; ", scene.Notes)}");
        }
        // e.g. the draft which has to start the scene starts another relay
        foreach (var scene in scenes.Where(s => s.Origin == ScriptOrigin.Draft))
        {
            scene.Notes.UnionWith(lostNotes);
            if (notFound.Count > 0 && notStarted.Contains(scene))
                scene.NeverStarts ??= $"None of the drafts starts {scene.Name}, and they start what does not exist: {string.Join(", ", notFound.Select(NameOf))}";
        }
        return scenes;
    }

    /// <summary>The column of a table which tells when a script runs.</summary>
    /// <param name="Table">of the things which start scripts</param>
    /// <param name="Column">with the id of the script</param>
    /// <param name="Keys">of a row of the table</param>
    /// <param name="Kind">what happens with the thing</param>
    private sealed record ScriptUser(string Table, string Column, string[] Keys, SceneTriggerKind Kind)
    {
        public ScriptedTrigger TriggerOf(IReadOnlyList<long> key) => new(Kind, (uint)key[0], key.Count > 1 ? (uint)key[1] : 0);
    }

    private static readonly ScriptUser QuestStart = new("quest_template", "StartScript", ["entry"], SceneTriggerKind.QuestAccept);
    private static readonly ScriptUser QuestEnd = new("quest_template", "CompleteScript", ["entry"], SceneTriggerKind.QuestReward);
    private static readonly ScriptUser Gossip = new("gossip_menu_option", "action_script_id", ["menu_id", "id"], SceneTriggerKind.GossipSelect);

    /// <returns>null = the script has the id of what starts it, or it is not known</returns>
    private static ScriptUser? UserOf(DbScriptTable table) => table switch
    {
        DbScriptTable.QuestStart => QuestStart,
        DbScriptTable.QuestEnd => QuestEnd,
        DbScriptTable.Gossip => Gossip,
        _ => null
    };

    /// <returns>null = the main actor has the quest, or it is not known who does</returns>
    private async Task<uint?> FindOtherGiver(uint quest, DbScriptTable table, uint mainEntry)
    {
        var relations = table == DbScriptTable.QuestStart ? await database.GetQuestStarters(quest) : await database.GetQuestEnders(quest);
        var givers = relations.Where(r => r.Type == QuestRelationObjectType.Creature).Select(r => r.Entry).ToList();
        return givers.Count == 0 || givers.Contains(mainEntry) ? null : givers[0];
    }

    /// <summary>The keys of the rows which have the script, with the drafts applied.</summary>
    private async Task<IReadOnlyList<IReadOnlyList<long>>> FindUsers(ScriptUser user, long script, ScriptDrafts drafts)
    {
        var changed = drafts.UpdatesOf(user.Table).Where(u => u.Fields.ContainsKey(user.Column)).ToList();
        var result = changed.Where(u => u.Fields[user.Column] == script).Select(u => u.Key).ToList();
        var rows = await executor.ExecuteSelectSql($"SELECT {string.Join(", ", user.Keys.Select(k => $"`{k}`"))} FROM `{user.Table}` WHERE `{user.Column}` = {script}");
        foreach (var row in rows)
        {
            long[] key = [.. Enumerable.Range(0, user.Keys.Length).Select(i => Convert.ToInt64(rows.Value(row, i)))];
            if (!changed.Any(u => u.Key.SequenceEqual(key)))
                result.Add(key);
        }
        return result;
    }

    private async Task<SpawnScript> ReadEvents(uint entry, ScriptDrafts drafts)
    {
        if (drafts.Of<EventAiDraft>(ScriptTools.EventAiUpdate).FirstOrDefault(d => d.EntryOrGuid == entry) is { } draft)
            return new SpawnScript(draft.Script.Events, ScriptOrigin.Draft);
        var current = await tools.TryRead<EventAiContent>(ScriptTools.EventAiGet, new EventAiReference(entry));
        return new SpawnScript(current?.Script.Events ?? [], current?.FromOpenDocument == true ? ScriptOrigin.OpenDocument : ScriptOrigin.Database);
    }

    private static string NameOf(DbScriptReference script) => new SniffScriptUse(script.Type, script.Id).ToString();

    /// <summary>The scripts at the points of one path are one scene.</summary>
    private async Task<IReadOnlyList<Root>> JoinPaths(IReadOnlyList<DbScriptReference> scripts, uint entry)
    {
        var atPoints = scripts.Where(s => s.Type == DbScriptTable.CreatureMovement).Select(s => s.Id).ToList();
        if (atPoints.Count == 0)
            return [.. scripts.Select(s => new Root(s, null))];
        var pathOf = await CreaturePath.WithScripts(executor, entry, atPoints);
        return [.. scripts.Select(s => s.Type == DbScriptTable.CreatureMovement && pathOf.TryGetValue(s.Id, out var path) ? new Root(null, path) : new Root(s, null)).Distinct()];
    }

    private static IReadOnlyList<DbScriptReference> NotStartedByOthers(IReadOnlyDictionary<DbScriptReference, IReadOnlyList<DbScriptRow>> drafts)
    {
        var started = drafts.Values.SelectMany(rows => rows).Where(r => r.Command == DbScriptCommand.StartRelay)
            .Select(r => new DbScriptReference(DbScriptTable.Relay, (long)r[DbScriptParameters.Relay])).ToHashSet();
        return drafts.Keys.Where(d => !started.Contains(d)).ToList();
    }

    /// <summary>The scripts which the main actor starts, and the ones with its lines.</summary>
    private async Task<IReadOnlyList<DbScriptReference>> Find(SceneContent content, IReadOnlyList<EventAiEvent> events)
    {
        var found = new List<DbScriptReference>();
        if (usage != null)
        {
            var texts = await usage.FindTexts(content.Texts);
            found.AddRange(texts.SelectMany(t => t.Scripts).Where(s => s.Table.HasValue).GroupBy(s => s).OrderByDescending(s => s.Count())
                .Select(s => new DbScriptReference(s.Key.Table!.Value, s.Key.Id)));
        }
        foreach (var action in events.SelectMany(e => e.Actions ?? []))
            found.AddRange((await executor.RelaysOf(action)).Select(id => new DbScriptReference(DbScriptTable.Relay, id)));
        if (usage != null)
            found.AddRange((await usage.FindScripts([content.MainEntry])).Of(content.MainEntry).Where(s => s.Table.HasValue).Select(s => new DbScriptReference(s.Table!.Value, s.Id)));
        return found.Distinct().ToList();
    }

    /// <summary>The ids of broadcast_text, without the ones of a random template.</summary>
    internal static IEnumerable<long> TextIdsOf(DbScriptRow row) =>
        Enumerable.Range(2, DbScriptParameters.MaxTexts - 1).Select(DbScriptParameters.RandomText).Prepend(DbScriptParameters.Text).Select(name => (long)row[name]).Where(id => id != 0);

    private async Task<IReadOnlyList<string>> TextsOf(DbScriptRow row, ScriptedScene scene)
    {
        IEnumerable<long> ids = row[DbScriptParameters.RandomTemplate] is not 0 and var template ? await executor.TargetsOf(RandomTemplate.Text, (long)template)
            : TextIdsOf(row);
        var texts = new List<string>();
        foreach (var id in ids)
        {
            var said = await database.TextsOf(id);
            texts.AddRange(said);
            if (said.Count == 0)
                scene.Notes.Add($"{scene.Name} says the text {id}, which is not in broadcast_text");
        }
        return texts;
    }

    /// <returns>null = not known, or one of several lines is said</returns>
    private async Task<IBroadcastText?> OnlyTextOf(DbScriptRow row) =>
        row[DbScriptParameters.RandomTemplate] == 0 && TextIdsOf(row).ToList() is [> 0 and var id] ? await database.GetBroadcastTextByIdAsync((uint)id) : null;

    /// <summary>Writes the rows of a script and of the relays it starts on one line of time.</summary>
    private sealed class Expansion(DbScriptSceneReader reader, ScriptedScene scene, IReadOnlyDictionary<DbScriptReference, IReadOnlyList<DbScriptRow>> drafts,
        ScriptDrafts allDrafts, IDbcSpellService? spells, SpellHits hits, uint mainEntry)
    {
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
                var time = e.Id == EventAiEventType.Spawned ? default : new TimeRange((int)e.Params[0], (int)Math.Max(e.Params[0], e.Params[1]));
                var isOptional = (e.Chance ?? EventAiEvent.Always) < EventAiEvent.Always || e.PhaseMask is not (null or 0) || e.Flags?.HasFlag(EventAiEventFlags.RandomAction) == true;
                var actions = e.Actions ?? [];
                for (int a = 0; a < actions.Count; ++a)
                    await AddAction(actions[a], new ScriptedStep { Place = new ScriptRow(scene.Name, i, a), Entry = actor.Entry, Runner = actor.Entry,
                        Time = time, IsOptional = isOptional, Kind = default }, actor, summoner, 0);
            }
        }

        /// <summary>It does what its EventAI does when it spawns.</summary>
        private async Task Summon(Actor summoner, uint entry, int? staysMs, TimeRange time, bool isOptional, int depth)
        {
            scene.Summons.Add(new ScriptedSummon(entry, time, staysMs));
            if (depth >= MaxDepth)
                return;
            var ai = await reader.ReadEvents(entry, allDrafts);
            var dead = EventAiScriptReader.DeadEventsOf(ai.Events).Select(e => e.Index).ToHashSet();
            for (int i = 0; i < ai.Events.Count; ++i)
                if (ai.Events[i] is { Id: EventAiEventType.Spawned } e && !dead.Contains(i))
                    foreach (var (a, action) in (e.Actions ?? []).Index())
                        await AddAction(action, new ScriptedStep
                        {
                            Place = new ScriptRow(ScriptedScene.NameOfCreature(entry), i, a), Entry = entry, Runner = entry, Time = time,
                            IsOptional = isOptional || e.Chance is < EventAiEvent.Always || e.PhaseMask is not (null or 0), Kind = default
                        }, new Actor(entry), summoner, depth + 1);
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
                    foreach (var (a, action) in (e.Actions ?? []).Index())
                        await AddAction(action, new ScriptedStep
                        {
                            Place = new ScriptRow(ScriptedScene.NameOfCreature(actor.Entry), i, a), Entry = actor.Entry, Runner = actor.Entry, Time = time, Kind = default,
                            IsOptional = isOptional || e.Chance is < EventAiEvent.Always || e.PhaseMask is not (null or 0)
                        }, actor, caster, depth + 1);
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
                    if ((await reader.executor.RelaysOf(action)).Contains(relay))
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

        /// <summary>When a spell hits the creature, all of its events for it run: what they do comes together with the relay.</summary>
        private async Task AddSameMoment(ScriptedTrigger trigger, IReadOnlyList<EventAiEvent> events, IReadOnlyDictionary<int, DeadEventReason> dead)
        {
            if (trigger.Kind != SceneTriggerKind.UseItem)
                return;
            var actor = new Actor(mainEntry);
            for (int i = 0; i < events.Count; ++i)
            {
                if (dead.ContainsKey(i) || ScriptedTrigger.Of(events[i]) is not { } own || (own.Kind, own.Id) != (trigger.Kind, trigger.Id))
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

        /// <summary>The other one made the event happen, or summoned the actor.</summary>
        private async Task AddAction(EventAiAction action, ScriptedStep step, Actor actor, Actor other, int depth)
        {
            switch (action.Id)
            {
                case EventAiActionType.Text or EventAiActionType.TextOfTemplate:
                    var texts = new List<string>();
                    foreach (var id in await reader.executor.TextIdsOf(action))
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
                case EventAiActionType.Despawn:
                    scene.Steps.Add(step with { Kind = SceneStepKind.Despawn, Time = step.Time.Later((int)action.Params[0]) });
                    break;
                case EventAiActionType.Cast:
                    scene.Steps.Add(step with { Kind = SceneStepKind.Cast, Ids = [(uint)action.Params[0]], OnSelf = (EventAiTarget)action.Params[1] == EventAiTarget.Self });
                    await SummonBySpell(actor, (uint)action.Params[0], step.Time, step.IsOptional, depth);
                    if ((EventAiTarget)action.Params[1] == EventAiTarget.Self)
                        await Hit(actor, actor, (uint)action.Params[0], step.Time, step.IsOptional, depth);
                    break;
                case EventAiActionType.StartRelayScript:
                    var relays = await reader.executor.RelaysOf(action);
                    var actors = Actors.OfRelay((EventAiTarget)action.Params[1], actor, other);
                    foreach (var relay in relays)
                        await Add(new DbScriptReference(DbScriptTable.Relay, relay), actors, step.Time, step.IsOptional || relays.Count > 1, depth + 1);
                    break;
            }
        }

        /// <summary>Goes along a path once, with the scripts and the pauses of its points. Speed 0 = the one of the creature.</summary>
        public async Task Follow(CreaturePath path, Actor actor, TimeRange start, bool isOptional, int depth, float speed = 0)
        {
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
                if (await PathTravel.SpawnOf(reader.database, actor.Entry, points[0].Position) is { } spawn)
                    places[actor] = spawn;
                else
                    scene.Notes.Add($"Where {actor.Entry} comes from is not known, it starts at the first point of the path");
            }
            var time = start;
            var leaves = start;
            var route = new List<ScenePosition>();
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
                    time = time.Later(PathTravel.TimeOf(distance, speed > 0 ? speed : PathTravel.SpeedOf(isRunning, template)));
                    // it goes without a stop to where it stops
                    if (point.WaitMs != 0 || point.Script != 0 || i == points.Count - 1)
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
                    await Add(new DbScriptReference(DbScriptTable.CreatureMovement, point.Script), Actors.Alone(actor), time, isOptional, depth + 1);
                time = time.Later(point.WaitMs);
            }
        }

        public async Task Add(DbScriptReference script, Actors actors, TimeRange start, bool isOptional, int depth)
        {
            var name = NameOf(script);
            if (depth > MaxDepth)
            {
                scene.Notes.Add($"{name} is started too deep, it is left out");
                return;
            }
            var rows = drafts.GetValueOrDefault(script) ?? (await reader.tools.TryRead<DbScriptContent>(ScriptTools.DbScriptGet, script))?.Rows;
            if (rows == null)
            {
                NotFound.Add(script);
                scene.Notes.Add($"{name} does not exist");
                return;
            }
            Scripts++;
            Started.Add(script);
            var isTerminated = false;
            var isRefused = false;
            var time = start;
            for (int i = 0; i < rows.Count; ++i)
            {
                var row = rows[i];
                if (row.Kind == DbScriptRowKind.Wait)
                    time = time.Later((int)(row.Milliseconds ?? 0));
                else if (row.Kind == DbScriptRowKind.If && row.ConditionId is { } condition && !await reader.executor.ExistsCondition(condition))
                    isRefused = true;
                else if (row.Kind == DbScriptRowKind.If)
                {
                    isRefused = false;
                    scene.Notes.Add($"{name} has steps which run only under the condition {row.ConditionId}: the sniff can't tell if it is right, check that it holds in the scene");
                }
                else if (row.Command == DbScriptCommand.TerminateScript && !isTerminated)
                {
                    var hasSearch = row[DbScriptParameters.SearchCreature] != 0 || row[DbScriptParameters.PoolId] != 0 || row.Buddy != null;
                    if (hasSearch || row.InIf == true)
                    {
                        isOptional = true;
                        scene.Notes.Add($"{name} can end at row {i}: the sniff can't tell if the reason is right");
                    }
                    else // it ends when nothing was found, or only then when something was
                        isTerminated = row[DbScriptParameters.SearchCondition] == 0;
                }
                else if (row.Kind == DbScriptRowKind.Step)
                    await AddStep(row, new ScriptRow(name, i), actors, time, isOptional || row.InIf == true,
                        isTerminated ? LostReason.Terminated : row.InIf == true && isRefused ? LostReason.NoCondition : LostReason.None, depth);
            }
        }

        private async Task AddStep(DbScriptRow row, ScriptRow place, Actors actors, TimeRange time, bool isOptional, LostReason lost, int depth)
        {
            var source = Resolve(row.Source ?? DbScriptObject.OriginalSource, row, actors);
            var target = Resolve(row.Target ?? DbScriptObject.OriginalTarget, row, actors);
            var areSame = AreSame(row, actors);
            if (row is { Buddy: { Mode: DbScriptBuddyMode.NearestByEntry, IsGameObject: not true, SearchValue: > 0 } buddy }
                && (row.Source == DbScriptObject.Buddy || row.Target == DbScriptObject.Buddy))
                scene.Searches.Add(new ScriptedSearch(place, actors.Source.Entry != 0 ? actors.Source.Entry : actors.Target.Entry, (uint)buddy.Entry, (int)buddy.SearchValue, time));
            if (row.Command == DbScriptCommand.StartRelay)
            {
                if (lost != LostReason.None)
                    return;
                var template = (long)row[DbScriptParameters.RandomTemplate];
                var relays = template != 0 ? await reader.executor.TargetsOf(RandomTemplate.Relay, template) : [(long)row[DbScriptParameters.Relay]];
                foreach (var relay in relays)
                    await Add(new DbScriptReference(DbScriptTable.Relay, relay), new Actors(source, target, areSame), time, isOptional || relays.Count > 1, depth + 1);
                return;
            }
            if (row.Command == DbScriptCommand.SetRun)
            {
                runs[source] = row[DbScriptParameters.Run] != 0;
                return;
            }
            if (row is { Command: DbScriptCommand.SetMovement, Variant: DbScriptParameters.WaypointVariant or DbScriptParameters.SplineVariant
                or DbScriptParameters.LinearVariant } && source.Entry != 0)
            {
                if ((DbScriptForcedMovement)row[DbScriptParameters.ForcedMovement] is var forced and (DbScriptForcedMovement.Walk or DbScriptForcedMovement.Run))
                    runs[source] = forced == DbScriptForcedMovement.Run;
                var isShared = ((DbScriptMovementFlags)row[DbScriptParameters.Flags]).HasFlag(DbScriptMovementFlags.WaypointPath);
                await Follow(new CreaturePath(isShared ? null : source.Entry, (long)row[DbScriptParameters.PathId]), source, time, isOptional, depth,
                    row.Variant == DbScriptParameters.SplineVariant ? (float)row[DbScriptParameters.Speed] : 0);
                return;
            }
            // the target of the command is the one who does it
            var actor = row.Command == DbScriptCommand.Despawn ? target : source;
            if (actor.Entry == 0 && row.Command != DbScriptCommand.KillCredit)
            {
                // (what the player does is no step)
                if (lost == LostReason.None && await Read(row, actor) is { Kind: SceneStepKind.Cast } cast)
                    foreach (var spell in cast.Ids)
                        await SummonBySpell(actor, spell, time, isOptional || cast.Ids.Count > 1, depth);
                return;
            }
            if (await Read(row, actor) is not { } step)
            {
                scene.Notes.Add($"Not compared: {row.CommandName ?? row.Command?.ToString()}{(row.Variant != null ? $" ({row.Variant})" : "")}");
                return;
            }
            if (lost == LostReason.None && IsLost(row, actors, time))
                lost = LostReason.SourceIsGone;
            if (lost == LostReason.None && !await HasSpawn(row))
                lost = LostReason.NoSuchSpawn;
            if (lost == LostReason.None && row.Command == DbScriptCommand.KillCredit && !source.CanBePlayer && !target.CanBePlayer)
                lost = LostReason.NoPlayer;
            // (a buddy can be another creature of the entry)
            if (step.Kind == SceneStepKind.Despawn && !isOptional && lost == LostReason.None && row.Target != DbScriptObject.Buddy)
                gone.TryAdd(actor, time.Max + (long)row[DbScriptParameters.DespawnDelay]);
            if (step is { Kind: SceneStepKind.Move or SceneStepKind.Jump, Position: { } position })
                places[actor] = position;
            scene.Steps.Add(WithTarget(step, target, areSame) with
            {
                Place = place, Entry = actor.Entry != 0 ? actor.Entry : mainEntry, IsOptional = isOptional, Lost = lost,
                IsOfAll = row.Buddy?.AllEligible == true && (row.Command == DbScriptCommand.Despawn ? row.Target : row.Source) == DbScriptObject.Buddy,
                Time = step.Kind == SceneStepKind.Despawn ? time.Later((int)row[DbScriptParameters.DespawnDelay]) : time
            });
            if (lost != LostReason.None)
                return;
            if (step.Kind == SceneStepKind.Summon)
                await Summon(source, step.Ids[0], (int)row[DbScriptParameters.DespawnDelay] is > 0 and var stays ? stays : null, time, isOptional, depth);
            else if (step.Kind == SceneStepKind.Cast)
                foreach (var spell in step.Ids)
                {
                    await SummonBySpell(source, spell, time, isOptional || step.Ids.Count > 1, depth);
                    await Hit(source, areSame ? source : target, spell, time, isOptional || step.Ids.Count > 1, depth);
                }
        }

        /// <summary>The server looks for the source again in every step, and for a buddy around it. A player who is the target can take
        /// its place, but only to find a buddy.</summary>
        private bool IsLost(DbScriptRow row, Actors actors, TimeRange time)
        {
            var source = row.Source ?? DbScriptObject.OriginalSource;
            if (!gone.TryGetValue(source == DbScriptObject.OriginalTarget ? actors.Target : actors.Source, out var since) || time.Min <= since)
                return false;
            return source != DbScriptObject.Buddy || row.Buddy?.Mode != DbScriptBuddyMode.ByGuid && actors.AreSame;
        }

        private async Task<bool> HasSpawn(DbScriptRow row) =>
            row.Buddy is not { Mode: DbScriptBuddyMode.ByGuid, IsGameObject: not true } buddy || row.Source != DbScriptObject.Buddy && row.Target != DbScriptObject.Buddy ||
            await reader.database.GetCreatureByGuidAsync((uint)buddy.Entry, (uint)buddy.SearchValue) != null;

        /// <summary>The buddy can be another creature of the same entry: it is itself only when it is both.</summary>
        private static bool AreSame(DbScriptRow row, Actors actors)
        {
            var (source, target) = (row.Source ?? DbScriptObject.OriginalSource, row.Target ?? DbScriptObject.OriginalTarget);
            return source == target || actors.AreSame && source != DbScriptObject.Buddy && target != DbScriptObject.Buddy;
        }

        /// <summary>A spell can choose its target on its own, then the one of the row says nothing.</summary>
        private ScriptedStep WithTarget(ScriptedStep step, Actor target, bool areSame)
        {
            if (step.Kind is not (SceneStepKind.Talk or SceneStepKind.Cast))
                return step;
            if (areSame)
                return step with { OnSelf = true };
            if (step.Kind == SceneStepKind.Cast && !(spells != null && step.Ids.All(spells.NeedsTarget)))
                return step;
            return target.Entry != 0 ? step with { TargetEntry = target.Entry } : step with { OnStarter = target.CanBePlayer };
        }

        private bool? IsByAnother(Actor actor) => actor.Entry == mainEntry ? actor.IsAnother : null;

        private async Task<ScriptedStep?> Read(DbScriptRow row, Actor actor)
        {
            var step = new ScriptedStep { Place = default, Entry = actor.Entry, IsByAnother = IsByAnother(actor), Time = default, Kind = default };
            ScenePosition Position() => new((float)row[DbScriptParameters.X], (float)row[DbScriptParameters.Y], (float)row[DbScriptParameters.Z]);
            uint Id(string parameter) => (uint)row[parameter];
            uint[] OneOf(string first, Func<int, string> others) =>
                [.. Enumerable.Range(1, DbScriptParameters.MaxRandom).Select(others).Prepend(first).Select(Id).Where(id => id != 0).DefaultIfEmpty(0u).Distinct()];
            switch (row.Command)
            {
                case DbScriptCommand.Talk:
                    var texts = await reader.TextsOf(row, scene);
                    var line = await reader.OnlyTextOf(row);
                    return texts.Count == 0 ? null : step with { Kind = SceneStepKind.Talk, Texts = texts,
                        HasLineEmote = line == null ? null : line.EmoteId1 != 0, LineType = line == null ? null : ((MangosChatType)line.ChatTypeId).InPackets };
                case DbScriptCommand.Emote:
                    return step with { Kind = SceneStepKind.Emote, Ids = OneOf(DbScriptParameters.Emote, DbScriptParameters.RandomEmote) };
                case DbScriptCommand.Move when row.Variant == null && Position() == default:
                    return step with { Kind = SceneStepKind.Turn, Orientation = (float)row[DbScriptParameters.O] };
                case DbScriptCommand.Move when row.Variant == null:
                    return step with
                    {
                        Kind = SceneStepKind.Move, Position = Position(), Runs = runs.GetValueOrDefault(actor),
                        Orientation = row[DbScriptParameters.O] is not 0 and var o ? (float)o : null
                    };
                case DbScriptCommand.SetMovement when row.Variant == DbScriptParameters.JumpVariant:
                    return step with
                    {
                        Kind = SceneStepKind.Jump, Position = Position(),
                        Jump = row[DbScriptParameters.Speed] is > 0 and var speed && row[DbScriptParameters.VerticalSpeed] is > 0 and var up ? JumpSpeed.WithVertical((float)speed, (float)up) : null
                    };
                case DbScriptCommand.Summon:
                    return step with { Kind = SceneStepKind.Summon, Ids = [Id(DbScriptParameters.Creature)], Position = Position(),
                        Orientation = row[DbScriptParameters.O] is not 0 and var facing ? (float)facing : null };
                case DbScriptCommand.Cast or DbScriptCommand.CastWithValues:
                    return step with { Kind = SceneStepKind.Cast, Ids = OneOf(DbScriptParameters.Spell, DbScriptParameters.RandomSpell) };
                case DbScriptCommand.Sound when row.Variant == null:
                    return step with { Kind = SceneStepKind.Sound, Ids = [Id(DbScriptParameters.Sound)] };
                case DbScriptCommand.Despawn:
                    return step with { Kind = SceneStepKind.Despawn };
                case DbScriptCommand.KillCredit:
                    return step with { Kind = SceneStepKind.KillCredit, Ids = [Id(DbScriptParameters.Creature)] };
                case DbScriptCommand.Faction:
                    return step with { Kind = SceneStepKind.Faction, Ids = [Id(DbScriptParameters.Faction)] };
                case DbScriptCommand.StandState:
                    return step with { Kind = SceneStepKind.StandState, Ids = [Id(DbScriptParameters.StandState)] };
                case DbScriptCommand.NpcFlags:
                    return step with
                    {
                        Kind = (DbScriptNpcFlagsMode)row[DbScriptParameters.Mode] == DbScriptNpcFlagsMode.Remove ? SceneStepKind.RemoveNpcFlags : SceneStepKind.AddNpcFlags,
                        Ids = [Id(DbScriptParameters.NpcFlags)]
                    };
                case DbScriptCommand.Face when row.Variant != DbScriptParameters.ResetFacingVariant && row[DbScriptParameters.ResetFacing] == 0:
                    return step with { Kind = SceneStepKind.Turn };
                default:
                    return null;
            }
        }

        private Actor Resolve(DbScriptObject who, DbScriptRow row, Actors actors) => who switch
        {
            DbScriptObject.OriginalSource => actors.Source,
            DbScriptObject.OriginalTarget => actors.Target,
            _ => row.Buddy is { IsGameObject: not true } buddy ? new Actor((uint)buddy.Entry, buddy.Mode == DbScriptBuddyMode.ByGuid ? buddy.SearchValue : null,
                // who looks for a buddy does not find itself, anybody else can find each of them
                IsAnother: buddy.Entry != mainEntry ? false : actors.Source is { IsAnother: not null } source && source.Entry == mainEntry ? true : null) : default
        };
    }
}
