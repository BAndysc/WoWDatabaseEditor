using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Managers;
using WDE.Common.Parameters;
using WDE.Common.Services;
using WDE.EventAiEditor;
using WDE.EventAiEditor.Data;
using WDE.EventAiEditor.Editor;
using WDE.EventAiEditor.Inspections;
using WDE.EventAiEditor.Models;
using WDE.MangosEventAiEditor.Mcp;
using WDE.Module.Attributes;
using WDE.SqlInterpreter.Changes;

namespace WDE.MangosEventAiEditor.Providers;

/// <summary>The EventAI scripts of SQL.</summary>
[AutoRegisterToParentScope]
[SingleInstance]
public class EventAiSqlReader(Lazy<IEventAiFactory> factory,
    Lazy<IEventAiDataManager> dataManager,
    Lazy<IEventAiDatabaseProvider> scripts,
    Lazy<IEventAiImporter> importer,
    Lazy<IEventAiInspectorService> inspectorService,
    Lazy<IParameterFactory> parameterFactory,
    Lazy<IMangosDatabaseProvider> database,
    Lazy<IDbcSpellService> spells) : ISqlScriptReader
{
    private const string Table = "creature_ai_scripts", Templates = "creature_template", EventAi = "EventAI";
    private const int DefaultChance = 100;
    /// <summary>Their first parameters are the least and the longest time until they run.</summary>
    private const int TimerInCombat = 0, TimerOutOfCombat = 1, TimerGeneric = 29;

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    public async Task<IReadOnlyList<SqlScript>> Read(SqlChanges sql, CancellationToken token)
    {
        var result = new List<SqlScript>();
        foreach (var added in sql.RowsOf(Table).Select(LineOf).GroupBy(l => l.CreatureIdOrGuid))
        {
            token.ThrowIfCancellationRequested();
            List<SqlProblem> problems = [.. added.GroupBy(l => l.Id).Where(g => g.Count() > 1).Select(g => SqlProblem.Of(DiagnosticSeverity.Error, $"The SQL adds the id {g.Key} twice"))];
            List<IEventAiLine> lines = [.. added];
            foreach (var line in await scripts.Value.GetScriptFor(added.Key))
                if (!sql.Deletes(Table, column => ValueOf(line, column)))
                {
                    if (lines.Exists(l => l.Id == line.Id))
                    {
                        if (!sql.IsUnsureAbout(added.Key) && !sql.IsUnsureAbout(line.Id))
                            problems.Add(SqlProblem.Of(DiagnosticSeverity.Warning, $"The database has the id {line.Id} already and the SQL does not delete it"));
                    }
                    else
                        lines.Add(line);
                }
            lines.Sort((a, b) => a.Id.CompareTo(b.Id));

            var script = new EventAiScript(new EventAiSolutionItem(added.Key), factory.Value, dataManager.Value, new EventAiMcpModelBuilder.EmptyMessageBoxService());
            await importer.Value.Import(script, true, lines);
            problems.AddRange(EventAiMcpModelBuilder.ToProblems(inspectorService.Value.GenerateInspections(script))
                .Concat(await EventAiMcpModelBuilder.MissingReferences(script, parameterFactory.Value, database.Value, sql))
                .Select(p => new SqlProblem { Severity = p.Severity, Message = p.Message, At = $"line {p.Line}" }));
            if (added.Key > 0)
                problems.AddRange(await ProblemsOfCreature((uint)added.Key, lines, sql));
            result.Add(new SqlScript($"EventAI {added.Key}", "eventai_update",
                JsonSerializer.SerializeToElement(new EventAiUpdateInput { EntryOrGuid = added.Key, Script = EventAiMcpModelBuilder.ToJson(script, dataManager.Value) }, Options), problems));
        }
        return result;
    }

    private async Task<IReadOnlyList<SqlProblem>> ProblemsOfCreature(uint entry, IReadOnlyList<IEventAiLine> lines, SqlChanges sql)
    {
        if (await database.Value.GetCreatureTemplate(entry) is not { } template)
            return sql.RowsOf(Templates).Any(row => row.Number("Entry") == entry) ? [] : [SqlProblem.Of(DiagnosticSeverity.Error, $"The database has no creature {entry}: the core skips its script")];
        List<SqlProblem> problems = [];
        var aiName = sql.UpdatedValue(Templates, "AIName", column => column == "entry" ? entry : null) as string ?? template.AIName;
        if (aiName != EventAi)
            problems.Add(SqlProblem.Of(DiagnosticSeverity.Error, $"The creature {entry} has the AIName '{aiName}' and the SQL does not set '{EventAi}': the script will not run"));

        var timers = lines.Where(l => l.EventType is TimerInCombat or TimerOutOfCombat or TimerGeneric && l.EventParam2 > 0).ToList();
        if (timers.Count > 0 && (await database.Value.GetCreaturesByEntryAsync(entry)).Count == 0 && sql.RowsOf("creature").All(row => row.Number("id") != entry) &&
            SummonTime.Find(spells.Value, entry) is { } summoned)
            problems.AddRange(timers.Select(t => summoned.ProblemOf(entry, t.EventParam1, t.EventParam2, actsAtItsEnd: false) is { } problem ? SqlProblem.Of(DiagnosticSeverity.Warning, problem, $"id {t.Id}") : null).OfType<SqlProblem>());
        return problems;
    }

    private static long? ValueOf(IEventAiLine line, string column) => column switch
    {
        "id" => line.Id,
        "creature_id" => line.CreatureIdOrGuid,
        "event_type" => line.EventType,
        _ => null
    };

    private static AbstractEventAiLine LineOf(SqlRow row)
    {
        var line = new AbstractEventAiLine
        {
            Id = (uint)row.Number("id"), CreatureIdOrGuid = (int)row.Number("creature_id"), EventType = (byte)row.Number("event_type"), EventInversePhaseMask = (int)row.Number("event_inverse_phase_mask"),
            EventChance = row.IndexOf("event_chance") < 0 ? DefaultChance : (uint)row.Number("event_chance"), EventFlags = (uint)row.Number("event_flags"), Comment = row.Text("comment") ?? ""
        };
        for (int i = 0; i < EventAiEvent.EventParamsCount; ++i)
            line.SetEventParam(i, (int)row.Number($"event_param{i + 1}"));
        for (int action = 0; action < EventAiMcpModelBuilder.MaxActions; ++action)
        {
            line.SetActionType(action, (uint)row.Number($"action{action + 1}_type"));
            for (int i = 0; i < EventAiAction.ActionParametersCount; ++i)
                line.SetActionParam(action, i, (int)row.Number($"action{action + 1}_param{i + 1}"));
        }
        return line;
    }
}
