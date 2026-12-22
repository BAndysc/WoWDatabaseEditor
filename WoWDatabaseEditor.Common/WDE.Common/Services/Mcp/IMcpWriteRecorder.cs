using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using WDE.Module.Attributes;
using WDE.SqlQueryGenerator;

namespace WDE.Common.Services.Mcp;

/// <summary>
/// Runs the SQL of an MCP write and records the change into the active editor session as the editors' own solution
/// items (table rows, scripts, conditions...), exactly like a save from an editor document: the session shows them
/// like any other item and opening one shows what changed. Without an open (unpaused) session it only executes.
/// </summary>
[UniqueProvider]
public interface IMcpWriteRecorder
{
    /// <param name="title">what was changed; names the raw-SQL session item used when the query parser cannot map
    /// the statements to editor items</param>
    /// <param name="query">the SQL the tool runs</param>
    /// <param name="execute">runs the query (exceptions propagate; nothing is recorded then)</param>
    /// <returns>session warnings (statements no editor item could be made for)</returns>
    Task<IReadOnlyList<string>> ExecuteAndRecord(string title, IQuery query, Func<Task> execute);

    /// <summary>
    /// For the script tools: records exactly this item, like the script editor's save. The item's own SQL has the
    /// AIName/areatrigger_scripts/inline action list changes, they must not show up as separate session items.
    /// </summary>
    Task ExecuteAndRecord(ISolutionItem item, Func<Task> execute);
}

[FallbackAutoRegister]
public class NoMcpWriteRecorder : IMcpWriteRecorder
{
    public async Task<IReadOnlyList<string>> ExecuteAndRecord(string title, IQuery query, Func<Task> execute)
    {
        await execute();
        return Array.Empty<string>();
    }

    public Task ExecuteAndRecord(ISolutionItem item, Func<Task> execute) => execute();
}
