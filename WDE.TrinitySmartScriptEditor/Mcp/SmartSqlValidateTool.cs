using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.CoreVersion;
using WDE.Common.Database;
using WDE.Common.Managers;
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
using WDE.TrinitySmartScriptEditor.Sql;

namespace WDE.TrinitySmartScriptEditor.Mcp;

public sealed class SmartSqlValidateInput
{
    [Description("SQL statements, the whole file: INSERT, UPDATE and DELETE of smart_scripts, creature_text, the waypoint tables, AIName...")]
    public required string Sql { get; init; }
}

public sealed class SmartSqlProblem
{
    [Description("Critical, Error, Warning or Info")]
    public required string Severity { get; init; }
    public required string Message { get; init; }
    [Description("The event or action it is about, as the editor shows it")]
    public string? At { get; init; }
}

public sealed class SmartSqlScript
{
    public required int EntryOrGuid { get; init; }
    public required string ScriptType { get; init; }
    public required int Rows { get; init; }
    public required List<SmartSqlProblem> Problems { get; init; }
}

public sealed class SmartSqlValidateOutput
{
    [Description("How many scripts the SQL adds, all of them were checked")]
    public required int Checked { get; init; }
    [Description("Only those with problems")]
    public required List<SmartSqlScript> Scripts { get; init; }
    [Description("Of the other tables and the SQL as a whole")]
    public required List<SmartSqlProblem> Problems { get; init; }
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
    ICurrentCoreVersion currentCoreVersion) : McpTool<SmartSqlValidateInput, SmartSqlValidateOutput>
{
    private const string SmartAi = "SmartAI", CreatureTemplates = "creature_template";
    private const int MaxStatementLength = 120;

    public override bool IsAvailable => currentCoreVersion.Current.SmartScriptFeatures.SupportedTypes.Count > 0;

    public override string Name => "smart_sql_validate";
    public override string Description => "Checks SQL with smart scripts before it is run; nothing is changed. It reads all scripts of the SQL together with their texts and paths and tells tables and columns which the database doesn't have, rows which the core skips (unknown or removed events and actions, yes/no parameters with other values), links to nowhere, timed lists whose delays look like times from the start, action invokers which are another creature and not the player, targets which are nobody, npc flags which never come back, vehicle accessories which the core skips, texts and paths which are missing or in a table the core doesn't read, conditions which belong to another row now, AIName which is not set, and everything smart_script_validate finds. Run it on your finished SQL.";

    protected override async Task<SmartSqlValidateOutput> Execute(SmartSqlValidateInput input, CancellationToken token)
    {
        var queries = evaluator.Value.Extract(input.Sql, out var notUnderstood).ToList();
        var content = SmartSqlContent.Read(queries);
        var problems = content.Problems.Select(p => Of(DiagnosticSeverity.Warning, p)).ToList();
        if (executor.Value.IsConnected)
        {
            problems.AddRange(SmartSqlColumnChecks.ProblemsOf(queries, await ColumnsOf(SmartSqlColumnChecks.TablesOf(queries))).Select(p => Of(DiagnosticSeverity.Critical, p)));
            problems.AddRange(await ProblemsOfAccessories(content));
        }
        problems.AddRange(ProblemsOfTexts(content));
        problems.AddRange(ProblemsOfPaths(content));

        var checks = new SmartSqlListChecks(smartDataManager.Value);
        var calls = SmartSqlListChecks.CallsOf(content.Scripts).ToList();
        // (those of a wrong table are told once for all)
        var newPaths = content.Paths.GroupBy(p => p.Path).ToDictionary(g => g.Key, g => g.OrderBy(p => p.Table == PathTable ? 0 : 1).First().LastPoint);
        var scripts = new List<SmartSqlScript>();
        foreach (var (key, lines) in content.Scripts)
        {
            token.ThrowIfCancellationRequested();
            IReadOnlyList<ISmartScriptLine> before = database.Value.IsConnected ? await scriptDatabase.Value.GetScriptFor(0, key.EntryOrGuid, key.Type) : [];
            IReadOnlyList<ISmartScriptLine> kept = content.Deletes(key) ? [] : before;
            List<ISmartScriptLine> all = [.. lines, .. kept.Where(k => !lines.Exists(l => l.Id == k.Id))];
            all.Sort((a, b) => a.Id.CompareTo(b.Id));
            List<SmartSqlProblem> found =
            [
                .. SmartSqlRowChecks.ProblemsOf(all, smartDataManager.Value).Select(p => Of(DiagnosticSeverity.Error, p)),
                .. calls.Where(c => c.Script == key).Select(checks.ProblemOf).OfType<string>().Select(p => Of(DiagnosticSeverity.Warning, p)),
                .. await ProblemsInDatabase(key, content),
                .. await Inspect(key, all, content, newPaths)
            ];
            // (a DELETE which is not understood can be for some of the rows)
            bool isUnsure = notUnderstood.Any(s => s.Contains(key.EntryOrGuid.ToString()));
            found.AddRange(SmartSqlConditionChecks.ProblemsOf(content.RowsWithConditions(key), content.DeletesConditionsOf(key) || isUnsure ? [] : await RowsWithConditions(key), before, all)
                .Select(p => Of(DiagnosticSeverity.Warning, p)));
            if (!isUnsure && kept.Where(k => lines.Exists(l => l.Id == k.Id)).Select(k => k.Id).ToList() is { Count: > 0 } twice)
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
            Checked = content.Scripts.Count,
            Scripts = scripts,
            Problems = problems,
            NotUnderstood = notUnderstood.Count == 0 ? null : [.. notUnderstood.Select(s => s.Length > MaxStatementLength ? s[..MaxStatementLength] + "..." : s)]
        };
    }

    /// <summary>Without the tables which the database doesn't have.</summary>
    private async Task<IReadOnlyDictionary<string, IReadOnlySet<string>>> ColumnsOf(IEnumerable<string> tables)
    {
        var existing = (await executor.Value.GetTables()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var columns = new Dictionary<string, IReadOnlySet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var table in tables.Where(existing.Contains))
            columns[table] = (await executor.Value.GetTableColumns(table)).Select(c => c.ColumnName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return columns;
    }

    private WaypointTables PathTable => currentCoreVersion.Current.SmartScriptFeatures.PathTable;

    private static SmartSqlProblem Of(DiagnosticSeverity severity, string message, string? at = null) => new() { Severity = severity.ToString(), Message = message, At = at };

    private async Task<IEnumerable<SmartSqlProblem>> Inspect(SmartSqlKey key, IReadOnlyList<ISmartScriptLine> lines, SmartSqlContent content, IReadOnlyDictionary<uint, uint> newPaths)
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
        return found.Select(p => new SmartSqlProblem { Severity = p.Severity, Message = p.Message, At = readable.GetValueOrDefault(p.Line) });
    }

    private async Task<IEnumerable<int>> RowsWithConditions(SmartSqlKey key) => database.Value.IsConnected
        ? (await scriptDatabase.Value.GetConditionsForScript(0, key.EntryOrGuid, key.Type)).Select(c => (int)c.SourceGroup - SmartSqlConditionChecks.GroupOffset)
        : [];

    private async Task<IReadOnlyList<SmartSqlProblem>> ProblemsInDatabase(SmartSqlKey key, SmartSqlContent content)
    {
        var problems = new List<SmartSqlProblem>();
        if (!database.Value.IsConnected)
            return problems;
        if (key is { Type: SmartScriptType.Creature, EntryOrGuid: > 0 and var entry } && !content.SetsAiName(CreatureTemplates, (uint)entry) &&
            await database.Value.GetCreatureTemplate((uint)entry) is { } template && template.AIName != SmartAi)
            problems.Add(Of(DiagnosticSeverity.Error, $"The creature {entry} has the AIName '{template.AIName}' and the SQL does not set '{SmartAi}': the script will not run"));
        return problems;
    }

    private static IEnumerable<SmartSqlProblem> ProblemsOfTexts(SmartSqlContent content) => content.Texts
        .Where(t => !Enum.IsDefined((CreatureTextType)t.Type))
        .GroupBy(t => t.Type)
        .Select(g => Of(DiagnosticSeverity.Error, $"The type {g.Key} of creature_text does not exist. Texts with it: {g.Count()} (creatures {string.Join(", ", g.Select(t => t.Entry).Distinct())}). " +
            $"Types: {string.Join(", ", Enum.GetValues<CreatureTextType>().Select(type => $"{(int)type} {type}"))}"));

    private async Task<IReadOnlyList<SmartSqlProblem>> ProblemsOfAccessories(SmartSqlContent content)
    {
        List<SmartSqlProblem> problems = [];
        foreach (var vehicle in content.AccessoriesWithoutClick)
            if (!(await executor.Value.ExecuteSelectSql($"SELECT 1 FROM `npc_spellclick_spells` WHERE `npc_entry` = {vehicle} LIMIT 1")).Any())
                problems.Add(Of(DiagnosticSeverity.Error, $"The vehicle {vehicle} has no row in npc_spellclick_spells: the core skips its rows of vehicle_template_accessory, and nobody sits on it"));
        return problems;
    }

    private IEnumerable<SmartSqlProblem> ProblemsOfPaths(SmartSqlContent content)
    {
        var started = content.Scripts.Values.SelectMany(lines => lines).Where(l => l.ActionType == SmartConstants.ActionStartWaypointsPath).Select(l => (uint)l.ActionParam2).ToHashSet();
        return content.Paths.Where(p => p.Table != PathTable && started.Contains(p.Path) && !content.Paths.Any(other => other.Table == PathTable && other.Path == p.Path))
            .Select(p => Of(DiagnosticSeverity.Error, $"The points of the path {p.Path} are in {p.TableName}, but this core looks for the paths of scripts in {PathTableName}: the creature will not move"));
    }

    private string PathTableName => currentCoreVersion.Current.SmartScriptFeatures.PathPoints.Table;
}
