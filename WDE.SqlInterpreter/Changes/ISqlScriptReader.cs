using System.Collections.Generic;
using System.ComponentModel;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Managers;
using WDE.Module.Attributes;

namespace WDE.SqlInterpreter.Changes;

public sealed class SqlProblem
{
    [Description("Critical, Error, Warning or Info")]
    public required string Severity { get; init; }
    public required string Message { get; init; }
    [Description("The event or action it is about, as the editor shows it")]
    public string? At { get; init; }

    public static SqlProblem Of(DiagnosticSeverity severity, string message, string? at = null) => new() { Severity = severity.ToString(), Message = message, At = at };
}

/// <summary>A script as it would be after the SQL.</summary>
/// <param name="Name">what it is, to tell it from the others</param>
/// <param name="Tool">the MCP tool which writes such a script</param>
/// <param name="Arguments">for the tool</param>
/// <param name="Problems">what the editor finds wrong in it</param>
public sealed record SqlScript(string Name, string Tool, JsonElement Arguments, IReadOnlyList<SqlProblem> Problems);

/// <summary>Reads the scripts of one script system out of SQL, in the form in which its editor has them.</summary>
[NonUniqueProvider]
public interface ISqlScriptReader
{
    /// <summary>The scripts to which the SQL adds rows, together with the rows which stay in the database.</summary>
    Task<IReadOnlyList<SqlScript>> Read(SqlChanges sql, CancellationToken token);

    /// <summary>What is wrong in the other rows, as far as they belong to the scripts.</summary>
    Task<IReadOnlyList<SqlProblem>> CheckOthers(SqlChanges sql) => Task.FromResult<IReadOnlyList<SqlProblem>>([]);
}
