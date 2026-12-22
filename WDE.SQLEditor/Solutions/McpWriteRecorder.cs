using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using WDE.Common;
using WDE.Common.Services.Mcp;
using WDE.Common.Services.QueryParser;
using WDE.Common.Sessions;
using WDE.Module.Attributes;
using WDE.SqlQueryGenerator;

namespace WDE.SQLEditor.Solutions;

/// <summary>
/// Same path as the 3D tools' live saves: the query parser turns the SQL into the editors' solution items BEFORE it
/// runs (the generic table parser reads the rows' current values as the originals, and only rows that exist count as
/// deleted), then after it ran every item goes to the session, whose SQL providers regenerate the item from the
/// database and merge it with an existing item of the same rows/script. Statements no editor knows fall back to a
/// raw custom-query item, so nothing executed is missing from the session.
/// </summary>
[AutoRegister]
[SingleInstance]
public class McpWriteRecorder : IMcpWriteRecorder
{
    private readonly Lazy<ISessionService> sessionService;
    private readonly Lazy<IQueryParserService> queryParser;

    public McpWriteRecorder(Lazy<ISessionService> sessionService, Lazy<IQueryParserService> queryParser)
    {
        this.sessionService = sessionService;
        this.queryParser = queryParser;
    }

    public async Task<IReadOnlyList<string>> ExecuteAndRecord(string title, IQuery query, Func<Task> execute)
    {
        var sessions = sessionService.Value;
        if (!sessions.IsOpened || sessions.IsPaused || string.IsNullOrWhiteSpace(query.QueryString))
        {
            await execute();
            return Array.Empty<string>();
        }

        IList<ISolutionItem> items;
        IList<string> errors;
        try
        {
            (items, errors) = await queryParser.Value.GenerateItemsForQuery(query.QueryString);
        }
        catch (Exception e)
        {
            items = Array.Empty<ISolutionItem>();
            errors = new List<string> { "The SQL could not be parsed into editor items: " + e.Message };
        }

        await execute();

        foreach (var item in items)
            await sessions.UpdateQuery(item);

        var warnings = new List<string>(errors);
        if (errors.Count > 0)
        {
            // keep the SQL itself: replaying the session must reproduce what was executed
            await sessions.UpdateQuery(new CustomSqlSolutionItem("mcp-" + Guid.NewGuid().ToString("N"))
            {
                Name = "MCP: " + title,
                Database = query.Database,
                Query = query.QueryString
            });
            warnings.Add($"Recorded in the session as the raw SQL item 'MCP: {title}'" +
                         (items.Count > 0 ? " (besides the editor items made from the rest)" : ""));
        }
        return warnings;
    }

    public async Task ExecuteAndRecord(ISolutionItem item, Func<Task> execute)
    {
        await execute();
        var sessions = sessionService.Value;
        if (sessions.IsOpened && !sessions.IsPaused)
            await sessions.UpdateQuery(item);
    }
}
