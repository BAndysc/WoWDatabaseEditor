using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Services.Mcp;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Drafts.Models;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Verification;

[AutoRegister]
[SingleInstance]
[RequiresCore("CMaNGOS-WoTLK", "CMaNGOS-TBC", "CMaNGOS-Classic")]
public partial class DbScriptSceneReader : ISniffSceneReader
{
    /// <summary>A relay can start itself again. The points of an escort start one script after the other.</summary>
    private const int MaxDepth = 20;
    private const int MaxSteps = 500;
    private const int MaxScripts = 20;

    /// <summary>Where a scene starts: a script, or a path of a creature with scripts at its points.</summary>
    private readonly record struct Root(DbScriptReference? Script, CreaturePath? Path);

    /// <summary>What the main actor does after its spawn, by EventAI.</summary>
    private readonly record struct SpawnScript(IReadOnlyList<EventAiEvent> Events, ScriptOrigin Origin);

    /// <summary>An EventAI starts a relay.</summary>
    /// <param name="Owner">of the EventAI</param>
    /// <param name="Target">of the action</param>
    private readonly record struct RelayStart(uint Owner, EventAiTarget Target);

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
        var reading = await Prepare(scripts, content);
        var scenes = new List<ScriptedScene>();
        var startedAtSpawn = new HashSet<DbScriptReference>();
        // with drafts it is only asked for when one of them is the EventAI
        if (scripts.DbScript == null && (reading.Drafts.Count == 0 || reading.Ai.Origin == ScriptOrigin.Draft)
            && await ReadSpawn(reading, startedAtSpawn) is { Steps.Count: > 0 } atSpawn)
            scenes.Add(atSpawn);
        var lost = new LostDrafts();
        foreach (var root in (await FindRoots(reading)).Where(r => r.Script == null || !startedAtSpawn.Contains(r.Script)).Take(MaxScripts))
            if (await ReadRoot(root, reading, lost) is { } scene)
                scenes.Add(scene);
        if (scripts.DbScript == null && (reading.Drafts.Count == 0 || reading.Ai.Origin == ScriptOrigin.Draft))
            scenes.AddRange(await ReadHits(reading, [.. scenes.Select(s => s.Trigger).OfType<ScriptedTrigger>()]));
        lost.TellIn(scenes);
        return scenes;
    }

    /// <summary>What all scenes of one call share.</summary>
    /// <param name="Scripts">which are asked for</param>
    /// <param name="Content">of the sniff</param>
    /// <param name="Drafts">of dbscripts</param>
    /// <param name="Ai">of the main actor</param>
    /// <param name="Dead">its events which never run</param>
    /// <param name="Relays">which the actors start</param>
    private sealed record Reading(SceneScripts Scripts, SceneContent Content, IReadOnlyDictionary<DbScriptReference, IReadOnlyList<DbScriptRow>> Drafts,
        SpawnScript Ai, IReadOnlyDictionary<int, DeadEventReason> Dead, IReadOnlyDictionary<long, RelayStart> Relays)
    {
        public uint MainEntry => Content.MainEntry;
        public Actor Summoner => new(Content.SummonerEntry ?? 0);

        public Expansion Expand(DbScriptSceneReader reader, ScriptedScene scene) => new(reader, scene, Drafts, Scripts.Drafts, Content.Spells, Content.Hits, Content.Places, MainEntry, Content.Steps);
    }

    /// <summary>The drafts which can't be found in any scene: the scenes which are there tell about them.</summary>
    private sealed class LostDrafts
    {
        public HashSet<string> Notes { get; } = new();
        public HashSet<ScriptedScene> NotStarted { get; } = new();
        public HashSet<DbScriptReference> NotFound { get; } = new();

        /// <summary>E.g. the draft which has to start the scene starts another relay.</summary>
        public void TellIn(IEnumerable<ScriptedScene> scenes)
        {
            foreach (var scene in scenes.Where(s => s.Origin == ScriptOrigin.Draft))
            {
                scene.Notes.UnionWith(Notes);
                if (NotFound.Count > 0 && NotStarted.Contains(scene))
                    scene.NeverStarts ??= $"None of the drafts starts {scene.Name}, and they start what does not exist: {string.Join(", ", NotFound.Select(NameOf))}";
            }
        }
    }

    private async Task<Reading> Prepare(SceneScripts scripts, SceneContent content)
    {
        var drafts = scripts.Drafts.Of<DbScriptDraft>(ScriptTools.DbScriptUpdate).ToDictionary(d => new DbScriptReference(d.Type, d.Id), d => d.Rows);
        var ai = await ReadEvents(content.MainEntry, scripts.Drafts);
        var relays = new Dictionary<long, RelayStart>();
        foreach (var entry in content.Steps.Select(s => s.Entry).Where(entry => entry != 0).Prepend(content.MainEntry).Distinct())
            foreach (var action in (entry == content.MainEntry ? ai : await ReadEvents(entry, scripts.Drafts)).Events.SelectMany(e => e.Actions ?? []).Where(a => a.Id == EventAiActionType.StartRelayScript))
                foreach (var relay in await executor.RelaysOf(scripts.Drafts, action))
                    relays.TryAdd(relay, new RelayStart(entry, (EventAiTarget)action.Params[1]));
        return new Reading(scripts, content, drafts, ai, EventAiScriptReader.DeadEventsOf(ai.Events).ToDictionary(e => e.Index, e => e.Reason), relays);
    }

    private async Task<IReadOnlyList<Root>> FindRoots(Reading reading) => reading.Scripts.DbScript is { } wanted ? [new Root(wanted, null)]
        : await JoinPaths(reading.Drafts.Count > 0 ? NotStartedByOthers(reading.Drafts) : await Find(reading.Content, reading.Ai.Events), reading.MainEntry, reading.Scripts.Drafts);

    /// <summary>What the main actor does after its spawn.</summary>
    /// <param name="reading">of this call</param>
    /// <param name="started">gets the scripts which are a part of it</param>
    private async Task<ScriptedScene> ReadSpawn(Reading reading, HashSet<DbScriptReference> started)
    {
        var alive = reading.Ai.Events.Where((_, i) => !reading.Dead.ContainsKey(i));
        var scene = new ScriptedScene
        {
            Name = ScriptedScene.NameOfCreature(reading.MainEntry), Origin = reading.Ai.Origin,
            // a timer is nothing which a sniff shows
            Trigger = alive.Any(e => e.Id == EventAiEventType.Spawned)
                && !reading.Ai.Events.Any(e => e.Id is EventAiEventType.TimerOutOfCombat or EventAiEventType.Timer) ? new ScriptedTrigger(SceneTriggerKind.Spawn) : null
        };
        var expansion = reading.Expand(this, scene);
        await expansion.AddSpawn(reading.Ai.Events, reading.Dead, new Actor(reading.MainEntry), reading.Summoner);
        if (scene.Steps.Count > 0)
            started.UnionWith(expansion.Started);
        return scene;
    }

    /// <summary>What the events of the main actor do themselves when a spell hits it, without a relay.</summary>
    /// <param name="reading">of this call</param>
    /// <param name="read">what starts the scenes which are read already: the events for it are in them</param>
    private async Task<IReadOnlyList<ScriptedScene>> ReadHits(Reading reading, IReadOnlyList<ScriptedTrigger> read)
    {
        var scenes = new List<ScriptedScene>();
        var seen = read.Where(t => t.Kind == SceneTriggerKind.UseItem).Select(t => t.Id).ToHashSet();
        foreach (var (i, e) in reading.Ai.Events.Index())
        {
            if (reading.Dead.ContainsKey(i) || ScriptedTrigger.Of(e) is not { Kind: SceneTriggerKind.UseItem } trigger || !seen.Add(trigger.Id))
                continue;
            var scene = new ScriptedScene { Name = ScriptedScene.NameOfEvent(reading.MainEntry, i), Origin = reading.Ai.Origin, Trigger = trigger };
            await reading.Expand(this, scene).AddSameMoment(trigger, reading.Ai.Events, reading.Dead);
            if (scene.Steps.Count == 0)
                continue;
            if (e.Actions?.Any(a => a.Id is EventAiActionType.SetPhase or EventAiActionType.ChangePhase) == true)
                scene.Notes.Add($"{scene.Name} changes the phase: what the timers of the new phase do comes after it and is not compared, read them before you call a step missing");
            scenes.Add(scene);
        }
        return scenes;
    }

    /// <returns>null = nothing of it can be compared</returns>
    private async Task<ScriptedScene?> ReadRoot(Root root, Reading reading, LostDrafts lost)
    {
        var isDraft = root.Script is { } script ? reading.Drafts.ContainsKey(script) : reading.Drafts.Count > 0;
        var scene = new ScriptedScene
        {
            Name = root.Path?.ToString() ?? NameOf(root.Script!), Origin = isDraft ? ScriptOrigin.Draft : ScriptOrigin.Database,
            Trigger = root.Script is { } started ? SpellOf(started, reading) is { } spell ? new ScriptedTrigger(SceneTriggerKind.SpellEvent, spell) : ScriptedTrigger.Of(started) : null
        };
        var expansion = reading.Expand(this, scene);
        if (root.Script is { Type: DbScriptTable.Relay, Id: var startedRelay })
            await expansion.FindStart(startedRelay, reading.Ai.Events, reading.Dead, reading.Drafts.Count > 1 || reading.Drafts.Count > 0 && reading.Ai.Origin == ScriptOrigin.Draft);
        else if (root.Script is { Type: DbScriptTable.Spell, Id: var hit })
            scene.StartedByScript = reading.Ai.Events.Index().Where(e => !reading.Dead.ContainsKey(e.Index) && (e.Item.Actions ?? []).Any(a => a.Id == EventAiActionType.Cast && a.Params[0] == hit))
                .Select(e => $"{ScriptedScene.NameOfEvent(reading.MainEntry, e.Index)} casts {hit} and").FirstOrDefault();
        else if (root.Script is { } used && UserOf(used.Type) is { } user && await FindUsers(user, used.Id, reading.Scripts.Drafts) is var users)
            (scene.Trigger, scene.NeverStarts) = users.Count > 0 ? (user.TriggerOf(users[0]), null) : (scene.Trigger, $"No row of {user.Table} has the {user.Column} {used.Id}");
        var otherGiver = root.Script is { Type: DbScriptTable.QuestStart or DbScriptTable.QuestEnd } && scene.Trigger is { Id: > 0 and var quest }
            ? await FindOtherGiver(quest, root.Script.Type, reading.MainEntry) : null;
        // an event is mostly started by a player, and a movement script by the one on the path: the actor can be a buddy of them
        var actor = otherGiver is { } giver ? new Actor(giver)
            : new Actor(reading.MainEntry, IsAnother: root.Script is { Type: DbScriptTable.Event or DbScriptTable.CreatureMovement } ? null : false);
        if (root.Path is { } path)
            await expansion.Follow(path, Actors.Alone(actor), default, false, 0);
        else
            await expansion.Add(root.Script!, ActorsOf(root.Script!, actor, reading), default, false, 0);
        // e.g. the player talks to one of the entry, and another one is summoned for the scene
        if (scene.Summons.Exists(s => s.Entry == reading.MainEntry))
            for (int i = 0; i < scene.Steps.Count; ++i)
                scene.Steps[i] = scene.Steps[i] with { IsByAnother = null };
        if (otherGiver is { } source && scene.Steps.Any(s => s.Entry == source))
            scene.Notes.Add($"The source of {scene.Name} is the one with the quest: {source}, not {reading.MainEntry}. Steps of {reading.MainEntry} need it as a buddy");
        if (!expansion.IsStarted)
            lost.NotStarted.Add(scene);
        if (isDraft)
            lost.NotFound.UnionWith(expansion.NotFound);
        if (scene.Steps.Count > 0)
            return scene;
        if (reading.Scripts.DbScript != null)
            throw new McpToolException(expansion.Scripts == 0 ? $"{scene.Name} does not exist" : $"{scene.Name} has no steps which can be compared. {string.Join("; ", scene.Notes)}");
        if (isDraft)
            lost.Notes.UnionWith(scene.Notes);
        return null;
    }

    /// <summary>The ones with which the server starts the script.</summary>
    private static Actors ActorsOf(DbScriptReference script, Actor actor, Reading reading) => script switch
    {
        { Type: DbScriptTable.Relay, Id: var relay } when reading.Relays.TryGetValue(relay, out var start) => start.Owner == reading.MainEntry
            ? Actors.OfRelay(start.Target, actor, start.Target == EventAiTarget.Spawner ? reading.Summoner : default) : Actors.OfRelay(start.Target, new Actor(start.Owner), default),
        { Type: DbScriptTable.Event } when SpellOf(script, reading) != null => new Actors(default, actor, false),
        // the player uses it
        { Type: DbScriptTable.GoUse or DbScriptTable.GoTemplateUse } => new Actors(default, Actor.GameObject, false),
        _ => new Actors(actor, default, false)
    };

    /// <returns>the spell of a player which sends the event of the script, null = none, or it has none</returns>
    private static uint? SpellOf(DbScriptReference script, Reading reading) => script.Type == DbScriptTable.Event ? reading.Content.Events.SpellOf(script.Id) : null;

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
        var current = await tools.TryReadExisting<EventAiContent>(drafts, ScriptTools.EventAiGet, new EventAiReference(entry));
        return new SpawnScript(current?.Script.Events ?? [], current?.FromOpenDocument == true ? ScriptOrigin.OpenDocument : ScriptOrigin.Database);
    }

    private static string NameOf(DbScriptReference script) => new SniffScriptUse(script.Type, script.Id).ToString();

    /// <summary>The scripts at the points of one path are one scene.</summary>
    private async Task<IReadOnlyList<Root>> JoinPaths(IReadOnlyList<DbScriptReference> scripts, uint entry, ScriptDrafts drafts)
    {
        var atPoints = scripts.Where(s => s.Type == DbScriptTable.CreatureMovement).Select(s => s.Id).ToList();
        if (atPoints.Count == 0)
            return [.. scripts.Select(s => new Root(s, null))];
        var pathOf = await CreaturePath.WithScripts(executor, entry, atPoints, drafts);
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
            found.AddRange((await executor.RelaysOf(ScriptDrafts.None, action)).Select(id => new DbScriptReference(DbScriptTable.Relay, id)));
        if (usage != null)
            found.AddRange((await usage.FindScripts([content.MainEntry])).Of(content.MainEntry).Where(s => s.Table.HasValue).Select(s => new DbScriptReference(s.Table!.Value, s.Id)));
        return found.Distinct().ToList();
    }

    /// <summary>The ids of broadcast_text, without the ones of a random template.</summary>
    internal static IEnumerable<long> TextIdsOf(DbScriptRow row) =>
        Enumerable.Range(2, DbScriptParameters.MaxTexts - 1).Select(DbScriptParameters.RandomText).Prepend(DbScriptParameters.Text).Select(name => (long)row[name]).Where(id => id != 0);

    private async Task<IReadOnlyList<string>> TextsOf(DbScriptRow row, ScriptedScene scene, ScriptDrafts scriptDrafts)
    {
        IEnumerable<long> ids = row[DbScriptParameters.RandomTemplate] is not 0 and var template ? await executor.TargetsOf(scriptDrafts, RandomTemplate.Text, (long)template)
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
}
