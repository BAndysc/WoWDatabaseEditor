using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.CoreVersion;
using WDE.Common.Database;
using WDE.Common.Managers;
using WDE.Common.Services;
using WDE.Common.Services.Mcp;
using WDE.Common.Utils;
using WDE.Module.Attributes;
using WDE.SmartScriptEditor;
using WDE.SmartScriptEditor.Data;
using WDE.SmartScriptEditor.Editor;
using WDE.SmartScriptEditor.Inspections;
using WDE.SmartScriptEditor.Inspections.Database;
using WDE.SmartScriptEditor.Models;
using WDE.SqlInterpreter;
using WDE.SqlInterpreter.Changes;
using WDE.TrinitySmartScriptEditor.Sql;

namespace WDE.TrinitySmartScriptEditor.Mcp;

public sealed class SmartSqlValidateInput
{
    [Description("SQL statements, the whole file: INSERT, UPDATE and DELETE of smart_scripts, creature_text, the waypoint tables, AIName...")]
    public required string Sql { get; init; }
}

public sealed class SmartSqlScript
{
    public required int EntryOrGuid { get; init; }
    public required string ScriptType { get; init; }
    public required int Rows { get; init; }
    public required List<SqlProblem> Problems { get; init; }
}

public sealed class SmartSqlValidateOutput
{
    [Description("How many scripts the SQL adds, all of them were checked")]
    public required int Checked { get; init; }
    [Description("Only those with problems")]
    public required List<SmartSqlScript> Scripts { get; init; }
    [Description("Of the other tables and the SQL as a whole")]
    public required List<SqlProblem> Problems { get; init; }
    [Description("Beginnings of the statements which were not read and so not checked")]
    public List<string>? NotUnderstood { get; init; }
}

[AutoRegisterToParentScope]
[SingleInstance]
public class SmartSqlValidateTool(Lazy<IQueryEvaluator> evaluator,
    Lazy<IDatabaseProvider> database,
    Lazy<IMySqlExecutor> executor,
    Lazy<ISmartScriptDatabaseProvider> scriptDatabase,
    Lazy<ISmartFactory> smartFactory,
    Lazy<ISmartDataManager> smartDataManager,
    Lazy<IEditorFeatures> editorFeatures,
    Lazy<ISmartScriptImporter> importer,
    Lazy<ISmartScriptInspectorService> inspectorService,
    Lazy<ISmartScriptDatabaseInspector> databaseInspector,
    Lazy<IDbcSpellService> spells,
    ICurrentCoreVersion currentCoreVersion) : McpTool<SmartSqlValidateInput, SmartSqlValidateOutput>
{
    private const string SmartAi = "SmartAI", CreatureTemplates = "creature_template";

    public override bool IsAvailable => currentCoreVersion.Current.SmartScriptFeatures.SupportedTypes.Count > 0;

    public override string Name => "smart_sql_validate";
    public override string Description => "Checks SQL with smart scripts before it is run; nothing is changed. It reads all scripts of the SQL together with their texts and paths and tells tables and columns which the database doesn't have, rows which the core skips (unknown or removed events and actions, yes/no parameters with other values), links to nowhere, timed lists whose delays look like times from the start, action invokers which are another creature and not the player, targets which are nobody, npc flags which never come back, vehicle accessories which the core skips, targets of spells which the SQL takes away from others, timers of a summoned creature which are longer than it stays, texts and paths which are missing or in a table the core doesn't read, conditions which belong to another row now or ask for a type of object which the core does not know, AIName which is not set, and everything smart_script_validate finds. Run it on your finished SQL.";

    protected override async Task<SmartSqlValidateOutput> Execute(SmartSqlValidateInput input, CancellationToken token)
    {
        var sql = SqlChanges.Read(evaluator.Value, input.Sql);
        var content = SmartSqlContent.Read(sql);
        var problems = content.Problems.Select(p => Of(DiagnosticSeverity.Warning, p)).ToList();
        if (executor.Value.IsConnected)
        {
            problems.AddRange((await SqlColumnChecks.ProblemsOf(sql, executor.Value)).Select(p => Of(DiagnosticSeverity.Critical, p)));
            problems.AddRange((await SpellTargetChecks.ProblemsOfTrinity(sql, executor.Value)).Select(p => Of(DiagnosticSeverity.Warning, p)));
            problems.AddRange((await SmartSqlObjectTypeChecks.ProblemsOfEntries(content.Conditions, database.Value)).Select(p => Of(DiagnosticSeverity.Error, p)));
            problems.AddRange(await ProblemsOfAccessories(content));
        }
        problems.AddRange(ProblemsOfTexts(content));
        problems.AddRange(ProblemsOfPaths(content));
        problems.AddRange(SmartSqlObjectTypeChecks.ProblemsOf(content.Conditions).Select(p => Of(DiagnosticSeverity.Error, p)));

        var checks = new SmartSqlListChecks(smartDataManager.Value);
        var calls = SmartSqlListChecks.CallsOf(content.Scripts).ToList();
        // (those of a wrong table are told once for all)
        var newPaths = content.Paths.GroupBy(p => p.Path).ToDictionary(g => g.Key, g => g.OrderBy(p => p.Table == PathTable ? 0 : 1).First().LastPoint);
        var scripts = new List<SmartSqlScript>();
        int countOfScripts = 0;
        foreach (var (key, lines) in content.Scripts)
        {
            token.ThrowIfCancellationRequested();
            IReadOnlyList<ISmartScriptLine> before = database.Value.IsConnected ? await scriptDatabase.Value.GetScriptFor(0, key.EntryOrGuid, key.Type) : [];
            var all = content.ScriptAfter(key, before);
            if (all.Count == 0)
                continue;
            ++countOfScripts;
            List<SqlProblem> found =
            [
                .. SmartSqlRowChecks.ProblemsOf(all, smartDataManager.Value).Select(p => Of(DiagnosticSeverity.Error, p)),
                .. calls.Where(c => c.Script == key).Select(checks.ProblemOf).OfType<string>().Select(p => Of(DiagnosticSeverity.Warning, p)),
                .. await ProblemsInDatabase(key, content),
                .. await ProblemsOfSummon(key, all, content, sql),
                .. await Inspect(key, all, content, newPaths)
            ];
            // (a DELETE which is not understood can be for some of the rows)
            bool isUnsure = sql.IsUnsureAbout(key.EntryOrGuid);
            found.AddRange(SmartSqlConditionChecks.ProblemsOf(content.RowsWithConditions(key), isUnsure ? [] : (await RowsWithConditions(key)).Where(row => !content.DeletesConditionsOf(key, row)), before, all)
                .Select(p => Of(DiagnosticSeverity.Warning, p)));
            if (!isUnsure && before.Where(k => lines.Exists(l => l.Id == k.Id) && !content.Deletes(k)).Select(k => k.Id).ToList() is { Count: > 0 } twice)
                found.Add(Of(DiagnosticSeverity.Warning, $"The database has the rows {string.Join(", ", twice)} already and the SQL does not delete them: the ids collide"));
            if (SmartSqlListChecks.LostNpcFlags(key, content.Scripts) is { } lost)
                found.Add(Of(DiagnosticSeverity.Warning, lost));
            if (key.Type == SmartScriptType.TimedActionList)
                found.AddRange(checks.ProblemsOf(lines, calls.Where(c => c.List == key.EntryOrGuid).ToList()).Select(p => Of(DiagnosticSeverity.Warning, p)));
            if (found.Count > 0)
                scripts.Add(new SmartSqlScript { EntryOrGuid = key.EntryOrGuid, ScriptType = key.Type.ToString(), Rows = lines.Count, Problems = found });
        }

        return new SmartSqlValidateOutput
        {
            Checked = countOfScripts,
            Scripts = scripts,
            Problems = problems,
            NotUnderstood = sql.NotUnderstood is { Count: > 0 } notUnderstood ? [.. notUnderstood] : null
        };
    }

    private WaypointTables PathTable => currentCoreVersion.Current.SmartScriptFeatures.PathTable;

    private static SqlProblem Of(DiagnosticSeverity severity, string message, string? at = null) => SqlProblem.Of(severity, message, at);

    private async Task<IEnumerable<SqlProblem>> Inspect(SmartSqlKey key, IReadOnlyList<ISmartScriptLine> lines, SmartSqlContent content, IReadOnlyDictionary<uint, uint> newPaths)
    {
        var item = new SmartScriptSolutionItem(key.EntryOrGuid, key.Type);
        var script = new SmartScript(item, smartFactory.Value, smartDataManager.Value, McpEmptyMessageBoxService.Instance, editorFeatures.Value, importer.Value);
        await importer.Value.Import(script, true, lines, [], null);

        var readable = new Dictionary<int, string>();
        foreach (var e in script.Events)
        {
            readable[e.VirtualLineId] = e.Readable.RemoveTags();
            foreach (var action in e.Actions)
                readable[action.VirtualLineId] = $"{e.Readable.RemoveTags()}: {action.Readable.RemoveTags()}";
        }
        IEnumerable<McpProblem> found =
        [
            .. inspectorService.Value.GenerateInspections(script).Select(McpProblem.Of),
            .. await SmartScriptTextCheck.MissingTextGroups(script, content.Texts),
            .. (await databaseInspector.Value.Inspect(script, newPaths)).Select(McpProblem.Of)
        ];
        return found.Select(p => new SqlProblem { Severity = p.Severity, Message = p.Message, At = readable.GetValueOrDefault(p.Line) });
    }

    private async Task<IEnumerable<int>> RowsWithConditions(SmartSqlKey key) => database.Value.IsConnected
        ? (await scriptDatabase.Value.GetConditionsForScript(0, key.EntryOrGuid, key.Type)).Select(c => (int)c.SourceGroup - SmartSqlConditionChecks.GroupOffset)
        : [];

    private async Task<IReadOnlyList<SqlProblem>> ProblemsInDatabase(SmartSqlKey key, SmartSqlContent content)
    {
        var problems = new List<SqlProblem>();
        if (!database.Value.IsConnected)
            return problems;
        if (key is { Type: SmartScriptType.Creature, EntryOrGuid: > 0 and var entry } && !content.SetsAiName(CreatureTemplates, (uint)entry) &&
            await database.Value.GetCreatureTemplate((uint)entry) is { } template && template.AIName != SmartAi)
            problems.Add(Of(DiagnosticSeverity.Error, $"The creature {entry} has the AIName '{template.AIName}' and the SQL does not set '{SmartAi}': the script will not run"));
        return problems;
    }

    /// <summary>Timers and lists of a creature which goes away before they end.</summary>
    private async Task<IEnumerable<SqlProblem>> ProblemsOfSummon(SmartSqlKey key, IReadOnlyList<ISmartScriptLine> lines, SmartSqlContent content, SqlChanges sql)
    {
        if (key is not { Type: SmartScriptType.Creature, EntryOrGuid: > 0 and var entry } || !database.Value.IsConnected)
            return [];
        var times = SmartSqlSummonChecks.TimesOf(lines, content.Scripts).ToList();
        if (times.Count == 0 || (await database.Value.GetCreaturesByEntryAsync((uint)entry)).Count > 0 || sql.RowsOf("creature").Any(row => row.Number("id") == entry) ||
            SummonTime.Find(spells.Value, (uint)entry) is not { } summoned)
            return [];
        return times.Select(t => summoned.ProblemOf((uint)entry, t.MinMs, t.MaxMs, actsAtItsEnd: true) is { } problem ? Of(DiagnosticSeverity.Warning, problem, $"row {t.Row}") : null).OfType<SqlProblem>();
    }

    private static IEnumerable<SqlProblem> ProblemsOfTexts(SmartSqlContent content) => content.Texts
        .Where(t => !Enum.IsDefined((CreatureTextType)t.Type))
        .GroupBy(t => t.Type)
        .Select(g => Of(DiagnosticSeverity.Error, $"The type {g.Key} of creature_text does not exist. Texts with it: {g.Count()} (creatures {string.Join(", ", g.Select(t => t.Entry).Distinct())}). " +
            $"Types: {string.Join(", ", Enum.GetValues<CreatureTextType>().Select(type => $"{(int)type} {type}"))}"));

    private async Task<IReadOnlyList<SqlProblem>> ProblemsOfAccessories(SmartSqlContent content)
    {
        List<SqlProblem> problems = [];
        foreach (var vehicle in content.AccessoriesWithoutClick)
            if (!(await executor.Value.ExecuteSelectSql($"SELECT 1 FROM `npc_spellclick_spells` WHERE `npc_entry` = {vehicle} LIMIT 1")).Any())
                problems.Add(Of(DiagnosticSeverity.Error, $"The vehicle {vehicle} has no row in npc_spellclick_spells: the core skips its rows of vehicle_template_accessory, and nobody sits on it"));
        return problems;
    }

    private IEnumerable<SqlProblem> ProblemsOfPaths(SmartSqlContent content)
    {
        var started = content.Scripts.Values.SelectMany(lines => lines).Where(l => l.ActionType == SmartConstants.ActionStartWaypointsPath).Select(l => (uint)l.ActionParam2).ToHashSet();
        return content.Paths.Where(p => p.Table != PathTable && started.Contains(p.Path) && !content.Paths.Any(other => other.Table == PathTable && other.Path == p.Path))
            .Select(p => Of(DiagnosticSeverity.Error, $"The points of the path {p.Path} are in {p.TableName}, but this core looks for the paths of scripts in {PathTableName}: the creature will not move"));
    }

    private string PathTableName => currentCoreVersion.Current.SmartScriptFeatures.PathPoints.Table;
}
