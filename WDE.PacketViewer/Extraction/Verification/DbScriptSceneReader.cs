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
        var references = scripts.DbScript is { } wanted ? [wanted] : drafts.Count > 0 ? NotStartedByOthers(drafts) : await Find(content);
        var scenes = new List<ScriptedScene>();
        foreach (var reference in references.Take(MaxScripts))
        {
            var scene = new ScriptedScene { Name = NameOf(reference), Origin = drafts.ContainsKey(reference) ? ScriptOrigin.Draft : ScriptOrigin.Database };
            var player = new Actor(0);
            await new Expansion(this, scene, drafts).Add(reference, new Actors(new Actor(content.MainEntry), player), default, false, 0);
            if (scene.Steps.Count > 0)
                scenes.Add(scene);
            else if (scripts.DbScript != null)
                throw new McpToolException($"{scene.Name} does not exist, or it has no steps which can be compared: {string.Join("; ", scene.Notes)}");
        }
        return scenes;
    }

    private static string NameOf(DbScriptReference script) => new SniffScriptUse(script.Type, script.Id).ToString();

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

    private async Task<IReadOnlyList<string>> TextsOf(DbScriptRow row, ScriptedScene scene)
    {
        IEnumerable<long> ids = row[DbScriptParameters.RandomTemplate] is not 0 and var template ? await TargetsOf(RandomTemplate.Text, (long)template)
            : Enumerable.Range(2, DbScriptParameters.MaxTexts - 1).Select(DbScriptParameters.RandomText).Prepend(DbScriptParameters.Text).Select(name => (long)row[name]).Where(id => id != 0);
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
        private readonly Dictionary<Actor, bool> runs = new();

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
            // the target of the command is the one who does it
            var actor = row.Command == DbScriptCommand.Despawn ? target : source;
            if (actor.Entry == 0)
                return;
            if (await Read(row, actor) is not { } step)
            {
                scene.Notes.Add($"Not compared: {row.CommandName ?? row.Command?.ToString()}{(row.Variant != null ? $" ({row.Variant})" : "")}");
                return;
            }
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
