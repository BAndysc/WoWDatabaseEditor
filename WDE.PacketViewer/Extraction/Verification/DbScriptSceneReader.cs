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
public class DbScriptSceneReader : ISniffSceneReader
{
    /// <summary>A relay can start itself again.</summary>
    private const int MaxDepth = 5;
    private const int MaxScripts = 20;

    private enum RandomTemplate
    {
        Text = 0,
        Relay = 1
    }

    /// <summary>Entry 0 = it is no creature, or not known.</summary>
    private readonly record struct Actor(uint Entry, long? Guid = null);

    private readonly record struct Actors(Actor Source, Actor Target);

    /// <summary>Where a scene starts: a script, or a path of a creature with scripts at its points.</summary>
    private readonly record struct Root(DbScriptReference? Script, CreaturePath? Path);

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
        var roots = scripts.DbScript is { } wanted ? [new Root(wanted, null)] : await JoinPaths(drafts.Count > 0 ? NotStartedByOthers(drafts) : await Find(content), content.MainEntry);
        var scenes = new List<ScriptedScene>();
        foreach (var root in roots.Take(MaxScripts))
        {
            var isDraft = root.Script is { } script ? drafts.ContainsKey(script) : drafts.Count > 0;
            var scene = new ScriptedScene { Name = root.Path?.ToString() ?? NameOf(root.Script!), Origin = isDraft ? ScriptOrigin.Draft : ScriptOrigin.Database };
            var expansion = new Expansion(this, scene, drafts);
            var actor = new Actor(content.MainEntry);
            if (root.Path is { } path)
                await expansion.Follow(path, actor, default, false, 0);
            else
                await expansion.Add(root.Script!, new Actors(actor, new Actor(0)), default, false, 0);
            if (scene.Steps.Count > 0)
                scenes.Add(scene);
            else if (scripts.DbScript != null)
                throw new McpToolException(expansion.Scripts == 0 ? $"{scene.Name} does not exist" : $"{scene.Name} has no steps which can be compared. {string.Join("; ", scene.Notes)}");
        }
        return scenes;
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
    private async Task<IReadOnlyList<DbScriptReference>> Find(SceneContent content)
    {
        var found = new List<DbScriptReference>();
        if (usage != null)
        {
            var texts = await usage.FindTexts(content.Texts);
            found.AddRange(texts.Values.SelectMany(t => t.Scripts).Where(s => s.Table.HasValue).GroupBy(s => s).OrderByDescending(s => s.Count())
                .Select(s => new DbScriptReference(s.Key.Table!.Value, s.Key.Id)));
        }
        if (await tools.TryRead<EventAiContent>(ScriptTools.EventAiGet, new EventAiReference(content.MainEntry)) is { } ai)
            foreach (var action in ai.Script.Events.SelectMany(e => e.Actions ?? []).Where(a => a.Id == EventAiActionType.StartRelayScript))
            {
                // a negative one is a random template
                if (action.Params[0] > 0)
                    found.Add(new DbScriptReference(DbScriptTable.Relay, action.Params[0]));
                else
                    found.AddRange((await TargetsOf(RandomTemplate.Relay, -action.Params[0])).Select(id => new DbScriptReference(DbScriptTable.Relay, id)));
            }
        if (usage != null && (await usage.FindScripts([content.MainEntry])).TryGetValue(content.MainEntry, out var scripts))
            found.AddRange(scripts.Where(s => s.Table.HasValue).Select(s => new DbScriptReference(s.Table!.Value, s.Id)));
        return found.Distinct().ToList();
    }

    private async Task<IReadOnlyList<long>> TargetsOf(RandomTemplate type, long template)
    {
        var rows = await executor.ExecuteSelectSql($"SELECT `target_id` FROM `dbscript_random_templates` WHERE `id` = {template} AND `type` = {(int)type}");
        return rows.Select(row => Convert.ToInt64(rows.Value(row, 0))).ToList();
    }

    /// <summary>The ids of broadcast_text, without the ones of a random template.</summary>
    internal static IEnumerable<long> TextIdsOf(DbScriptRow row) =>
        Enumerable.Range(2, DbScriptParameters.MaxTexts - 1).Select(DbScriptParameters.RandomText).Prepend(DbScriptParameters.Text).Select(name => (long)row[name]).Where(id => id != 0);

    private async Task<IReadOnlyList<string>> TextsOf(DbScriptRow row, ScriptedScene scene)
    {
        IEnumerable<long> ids = row[DbScriptParameters.RandomTemplate] is not 0 and var template ? await TargetsOf(RandomTemplate.Text, (long)template)
            : TextIdsOf(row);
        var texts = new List<string>();
        foreach (var id in ids)
        {
            if (await database.GetBroadcastTextByIdAsync((uint)id) is { } text)
                texts.AddRange(new[] { text.Text, text.Text1 }.OfType<string>().Where(t => t.Length > 0).Distinct());
            else
                scene.Notes.Add($"{scene.Name} says the text {id}, which is not in broadcast_text");
        }
        return texts;
    }

    /// <summary>Writes the rows of a script and of the relays it starts on one line of time.</summary>
    private sealed class Expansion(DbScriptSceneReader reader, ScriptedScene scene, IReadOnlyDictionary<DbScriptReference, IReadOnlyList<DbScriptRow>> drafts)
    {
        /// <summary>It is there already.</summary>
        private const float SamePlaceYards = 1;

        private readonly Dictionary<Actor, bool> runs = new();
        private readonly Dictionary<Actor, ScenePosition> places = new();

        /// <summary>How many of the scripts exist.</summary>
        public int Scripts { get; private set; }

        /// <summary>Goes along a path once, with the scripts and the pauses of its points.</summary>
        public async Task Follow(CreaturePath path, Actor actor, TimeRange start, bool isOptional, int depth)
        {
            var points = await path.Read(reader.executor);
            if (points.Count == 0)
            {
                scene.Notes.Add($"{path} does not exist");
                return;
            }
            scene.Notes.Add($"The times on {path} are computed from the distances and the speed");
            var template = await reader.database.GetCreatureTemplate(actor.Entry);
            if (!places.ContainsKey(actor))
            {
                if (await PathTravel.SpawnOf(reader.database, actor.Entry) is { } spawn)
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
                    time = time.Later(PathTravel.TimeOf(distance, isRunning, template));
                    // it goes without a stop to where it stops
                    if (point.WaitMs != 0 || point.Script != 0 || i == points.Count - 1)
                    {
                        scene.Steps.Add(new ScriptedStep
                        {
                            Place = new ScriptRow(path.ToString(), i), Kind = SceneStepKind.Move, Entry = actor.Entry, Time = leaves, Position = point.Position, Runs = isRunning, IsOptional = isOptional,
                            Route = route, Arrival = time
                        });
                        route = [];
                    }
                }
                places[actor] = point.Position;
                if (point.Script != 0)
                    await Add(new DbScriptReference(DbScriptTable.CreatureMovement, point.Script), new Actors(actor, actor), time, isOptional, depth + 1);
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
                scene.Notes.Add($"{name} does not exist");
                return;
            }
            Scripts++;
            var time = start;
            for (int i = 0; i < rows.Count; ++i)
            {
                var row = rows[i];
                if (row.Kind == DbScriptRowKind.Wait)
                    time = time.Later((int)(row.Milliseconds ?? 0));
                else if (row.Kind == DbScriptRowKind.Step)
                    await AddStep(row, new ScriptRow(name, i), actors, time, isOptional || row.InIf == true, depth);
            }
        }

        private async Task AddStep(DbScriptRow row, ScriptRow place, Actors actors, TimeRange time, bool isOptional, int depth)
        {
            var source = Resolve(row.Source ?? DbScriptObject.OriginalSource, row, actors);
            var target = Resolve(row.Target ?? DbScriptObject.OriginalTarget, row, actors);
            if (row.Command == DbScriptCommand.StartRelay)
            {
                var template = (long)row[DbScriptParameters.RandomTemplate];
                var relays = template != 0 ? await reader.TargetsOf(RandomTemplate.Relay, template) : [(long)row[DbScriptParameters.Relay]];
                foreach (var relay in relays)
                    await Add(new DbScriptReference(DbScriptTable.Relay, relay), new Actors(source, target), time, isOptional || relays.Count > 1, depth + 1);
                return;
            }
            if (row.Command == DbScriptCommand.SetRun)
            {
                runs[source] = row[DbScriptParameters.Run] != 0;
                return;
            }
            if (row is { Command: DbScriptCommand.SetMovement, Variant: DbScriptParameters.WaypointVariant } && source.Entry != 0)
            {
                if ((DbScriptForcedMovement)row[DbScriptParameters.ForcedMovement] is var forced and (DbScriptForcedMovement.Walk or DbScriptForcedMovement.Run))
                    runs[source] = forced == DbScriptForcedMovement.Run;
                var isShared = ((DbScriptMovementFlags)row[DbScriptParameters.Flags]).HasFlag(DbScriptMovementFlags.WaypointPath);
                await Follow(new CreaturePath(isShared ? null : source.Entry, (long)row[DbScriptParameters.PathId]), source, time, isOptional, depth);
                return;
            }
            // the target of the command is the one who does it
            var actor = row.Command == DbScriptCommand.Despawn ? target : source;
            if (actor.Entry == 0)
                return;
            if (await Read(row, actor) is not { } step)
            {
                scene.Notes.Add($"Not compared: {row.CommandName ?? row.Command?.ToString()}{(row.Variant != null ? $" ({row.Variant})" : "")}");
                return;
            }
            if (step is { Kind: SceneStepKind.Move or SceneStepKind.Jump, Position: { } position })
                places[actor] = position;
            scene.Steps.Add(step with
            {
                Place = place, Entry = actor.Entry, IsOptional = isOptional,
                Time = step.Kind == SceneStepKind.Despawn ? time.Later((int)row[DbScriptParameters.DespawnDelay]) : time
            });
        }

        private async Task<ScriptedStep?> Read(DbScriptRow row, Actor actor)
        {
            var step = new ScriptedStep { Place = default, Entry = actor.Entry, Time = default, Kind = default };
            ScenePosition Position() => new((float)row[DbScriptParameters.X], (float)row[DbScriptParameters.Y], (float)row[DbScriptParameters.Z]);
            uint Id(string parameter) => (uint)row[parameter];
            uint[] OneOf(string first, Func<int, string> others) =>
                [.. Enumerable.Range(1, DbScriptParameters.MaxRandom).Select(others).Prepend(first).Select(Id).Where(id => id != 0).DefaultIfEmpty(0u).Distinct()];
            switch (row.Command)
            {
                case DbScriptCommand.Talk:
                    var texts = await reader.TextsOf(row, scene);
                    return texts.Count == 0 ? null : step with { Kind = SceneStepKind.Talk, Texts = texts };
                case DbScriptCommand.Emote:
                    return step with { Kind = SceneStepKind.Emote, Ids = OneOf(DbScriptParameters.Emote, DbScriptParameters.RandomEmote) };
                case DbScriptCommand.Move when row.Variant == null && Position() == default:
                    return step with { Kind = SceneStepKind.Turn, Orientation = (float)row[DbScriptParameters.O] };
                case DbScriptCommand.Move when row.Variant == null:
                    return step with
                    {
                        Kind = SceneStepKind.Move, Position = Position(), Runs = runs.TryGetValue(actor, out var run) ? run : null,
                        Orientation = row[DbScriptParameters.O] is not 0 and var o ? (float)o : null
                    };
                case DbScriptCommand.SetMovement when row.Variant == DbScriptParameters.JumpVariant:
                    return step with { Kind = SceneStepKind.Jump, Position = Position() };
                case DbScriptCommand.Summon:
                    return step with { Kind = SceneStepKind.Summon, Ids = [Id(DbScriptParameters.Creature)], Position = Position() };
                case DbScriptCommand.Cast or DbScriptCommand.CastWithValues:
                    return step with { Kind = SceneStepKind.Cast, Ids = OneOf(DbScriptParameters.Spell, DbScriptParameters.RandomSpell) };
                case DbScriptCommand.Sound when row.Variant == null:
                    return step with { Kind = SceneStepKind.Sound, Ids = [Id(DbScriptParameters.Sound)] };
                case DbScriptCommand.Despawn:
                    return step with { Kind = SceneStepKind.Despawn };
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

        private static Actor Resolve(DbScriptObject who, DbScriptRow row, Actors actors) => who switch
        {
            DbScriptObject.OriginalSource => actors.Source,
            DbScriptObject.OriginalTarget => actors.Target,
            _ => row.Buddy is { IsGameObject: not true } buddy ? new Actor((uint)buddy.Entry, buddy.Mode == DbScriptBuddyMode.ByGuid ? buddy.SearchValue : null) : default
        };
    }
}
