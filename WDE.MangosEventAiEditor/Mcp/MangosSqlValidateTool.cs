using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Managers;
using WDE.Common.Services.Mcp;
using WDE.Module.Attributes;
using WDE.SqlInterpreter;
using WDE.SqlInterpreter.Changes;

namespace WDE.MangosEventAiEditor.Mcp;

public sealed class MangosSqlValidateInput
{
    [Description("SQL statements, the whole file: INSERT, UPDATE and DELETE of creature_ai_scripts, the dbscripts_on_ tables, paths, spell targets...")]
    public required string Sql { get; init; }
}

public sealed class MangosSqlScript
{
    [Description("EventAI and the entry (or the negative guid) of the creature, or the dbscripts table and the id")]
    public required string Script { get; init; }
    public required IReadOnlyList<SqlProblem> Problems { get; init; }
}

public sealed class MangosSqlValidateOutput
{
    [Description("How many scripts the SQL adds, all of them were checked")]
    public required int Checked { get; init; }
    [Description("Only those with problems")]
    public required IReadOnlyList<MangosSqlScript> Scripts { get; init; }
    [Description("Of the other tables and the SQL as a whole")]
    public required IReadOnlyList<SqlProblem> Problems { get; init; }
    [Description("Beginnings of the statements which were not read and so not checked")]
    public IReadOnlyList<string>? NotUnderstood { get; init; }
}

[AutoRegisterToParentScope]
[SingleInstance]
public class MangosSqlValidateTool(Lazy<IQueryEvaluator> evaluator, Lazy<IMySqlExecutor> executor, Lazy<IEnumerable<ISqlScriptReader>> readers) : McpTool<MangosSqlValidateInput, MangosSqlValidateOutput>
{
    public override string Name => "mangos_sql_validate";

    public override string Description => "Checks SQL with CMaNGOS scripts before it is run; nothing is changed. It reads the EventAI scripts and dbscripts of the SQL together with the rows which stay in the database " +
        "and tells tables and columns which the database doesn't have, everything eventai_validate and dbscript_validate find, texts, relays and scripts of path points which are neither in the SQL nor in the database, " +
        "ids which are used already, AIName which is not set, timers of a summoned creature which are longer than it stays, and targets of spells (spell_script_target) which the SQL takes away from others. Run it on your finished SQL.";

    protected override async Task<MangosSqlValidateOutput> Execute(MangosSqlValidateInput input, CancellationToken token)
    {
        var sql = SqlChanges.Read(evaluator.Value, input.Sql);
        List<SqlProblem> problems = [];
        if (executor.Value.IsConnected)
        {
            problems.AddRange((await SqlColumnChecks.ProblemsOf(sql.Queries, executor.Value)).Select(p => SqlProblem.Of(DiagnosticSeverity.Critical, p)));
            problems.AddRange((await SpellTargetChecks.ProblemsOfMangos(sql, executor.Value)).Select(p => SqlProblem.Of(DiagnosticSeverity.Warning, p)));
        }
        List<SqlScript> scripts = [];
        foreach (var reader in readers.Value)
        {
            scripts.AddRange(await reader.Read(sql, token));
            problems.AddRange(await reader.CheckOthers(sql));
        }
        return new MangosSqlValidateOutput
        {
            Checked = scripts.Count,
            Scripts = [.. scripts.Where(s => s.Problems.Count > 0).Select(s => new MangosSqlScript { Script = s.Name, Problems = s.Problems })],
            Problems = problems,
            NotUnderstood = sql.NotUnderstood is { Count: > 0 } notUnderstood ? notUnderstood : null
        };
    }
}
