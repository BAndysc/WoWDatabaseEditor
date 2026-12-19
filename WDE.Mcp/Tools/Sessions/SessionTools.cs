using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Sessions;
using WDE.Common.Solution;
using WDE.Common.Services.Mcp;
using WDE.Module.Attributes;

namespace WDE.Mcp.Tools.Sessions;

public sealed class SessionStatusOutput
{
    public bool IsOpened { get; init; }
    public string? Name { get; init; }
    public bool IsPaused { get; init; }
    [Description("What the session contains (one entry per saved document / MCP write)")]
    public required List<string> Items { get; init; }
}

[AutoRegister]
[SingleInstance]
public class SessionStatusTool : McpTool<EmptyInput, SessionStatusOutput>
{
    private readonly ISessionService sessionService;
    private readonly ISolutionItemNameRegistry nameRegistry;

    public SessionStatusTool(ISessionService sessionService, ISolutionItemNameRegistry nameRegistry)
    {
        this.sessionService = sessionService;
        this.nameRegistry = nameRegistry;
    }

    public override string Name => "session_status";
    public override string Description => "Reports the editor's active session (the record of every change saved to the database: user saves, and the writes MCP tools execute, recorded as the editors' own items - table rows, scripts, conditions) - whether one is open, its name and its items. Changes made while no session is open are not recorded anywhere: start one with session_begin before making changes.";

    protected override async Task<SessionStatusOutput> Execute(EmptyInput input, CancellationToken token)
    {
        var current = sessionService.CurrentSession;
        var items = new List<string>();
        if (current != null)
            foreach (var (item, _) in current.ToList())
                items.Add(await nameRegistry.GetNameAsync(item));
        return new SessionStatusOutput
        {
            IsOpened = sessionService.IsOpened,
            Name = current?.Name,
            IsPaused = sessionService.IsPaused,
            Items = items
        };
    }
}

public sealed class SessionBeginInput
{
    [Description("Session name, e.g. 'Westfall - Secrets of the Tower'")]
    public required string Name { get; init; }
}

[AutoRegister]
[SingleInstance]
public class SessionBeginTool : McpTool<SessionBeginInput, SessionStatusOutput>
{
    private readonly ISessionService sessionService;

    public SessionBeginTool(ISessionService sessionService)
    {
        this.sessionService = sessionService;
    }

    public override string Name => "session_begin";
    public override string Description => "Starts a new editor session (like File -> New session): from now on every saved document and every write an MCP tool executes is recorded in it, so the user can review the changes and export them (Finalize). Refused when a session is already open - check session_status first.";
    public override bool Mutating => true;

    protected override Task<SessionStatusOutput> Execute(SessionBeginInput input, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(input.Name))
            throw new McpToolException("The session needs a name");
        if (sessionService.IsOpened)
            throw new McpToolException($"A session is already open ('{sessionService.CurrentSession?.Name}') - changes are recorded in it. session_close closes it (kept in the sessions list) when the new task needs its own session.");
        sessionService.BeginSession(input.Name.Trim());
        return Task.FromResult(new SessionStatusOutput
        {
            IsOpened = sessionService.IsOpened,
            Name = sessionService.CurrentSession?.Name,
            IsPaused = sessionService.IsPaused,
            Items = new List<string>()
        });
    }
}

public sealed class SessionQueryOutput
{
    public string? Name { get; init; }
    public required string Sql { get; init; }
}

[AutoRegister]
[SingleInstance]
public class SessionQueryTool : McpTool<EmptyInput, SessionQueryOutput>
{
    private readonly ISessionService sessionService;

    public SessionQueryTool(ISessionService sessionService)
    {
        this.sessionService = sessionService;
    }

    public override string Name => "session_query";
    public override string Description => "Returns the SQL of the active editor session - everything recorded so far (what Finalize would export).";

    protected override Task<SessionQueryOutput> Execute(EmptyInput input, CancellationToken token)
    {
        if (!sessionService.IsOpened)
            throw new McpToolException("No session is open (session_begin starts one)");
        return Task.FromResult(new SessionQueryOutput
        {
            Name = sessionService.CurrentSession?.Name,
            Sql = sessionService.GenerateCurrentQuery() ?? ""
        });
    }
}

[AutoRegister]
[SingleInstance]
public class SessionDiscardTool : McpTool<EmptyInput, SessionStatusOutput>
{
    private readonly ISessionService sessionService;

    public SessionDiscardTool(ISessionService sessionService)
    {
        this.sessionService = sessionService;
    }

    public override string Name => "session_discard";
    public override string Description => "Closes the active editor session and moves it to the deleted sessions (the user can restore it from the sessions panel). The database is NOT changed: the changes recorded in it stay applied. Only for a session started for the current task that turned out wrong - never discard a session the user started.";
    public override bool Mutating => true;

    protected override Task<SessionStatusOutput> Execute(EmptyInput input, CancellationToken token)
    {
        if (!sessionService.IsOpened)
            throw new McpToolException("No session is open");
        try
        {
            sessionService.ForgetCurrent();
        }
        catch (Exception e)
        {
            // ForgetCurrent then opens another session, which can fail to load (an item of a table without a definition
            // any more) - the discard itself is done by then
            Console.WriteLine("session_discard: reopening another session failed: " + e.Message);
        }
        // ForgetCurrent opens ANOTHER session when one exists (the first in the list) - the next writes went into an
        // old session and session_begin was refused; leave no session open, saved
        if (sessionService.IsOpened)
            sessionService.Open(null);
        sessionService.Save();
        return Task.FromResult(new SessionStatusOutput
        {
            IsOpened = sessionService.IsOpened,
            Name = sessionService.CurrentSession?.Name,
            IsPaused = sessionService.IsPaused,
            Items = new List<string>()
        });
    }
}

[AutoRegister]
[SingleInstance]
public class SessionCloseTool : McpTool<EmptyInput, SessionStatusOutput>
{
    private readonly ISessionService sessionService;

    public SessionCloseTool(ISessionService sessionService)
    {
        this.sessionService = sessionService;
    }

    public override string Name => "session_close";
    public override string Description => "Closes the active editor session WITHOUT deleting it (it stays in the sessions list; the user can reopen, finalize or export it). Use it before session_begin when a new session is wanted for another task.";
    public override bool Mutating => true;

    protected override Task<SessionStatusOutput> Execute(EmptyInput input, CancellationToken token)
    {
        if (!sessionService.IsOpened)
            throw new McpToolException("No session is open");
        sessionService.Open(null);
        // Open(null) only forgets the current session in memory - without saving, the editor reopened it on the
        // next start (and the next MCP writes went into it again)
        sessionService.Save();
        return Task.FromResult(new SessionStatusOutput
        {
            IsOpened = sessionService.IsOpened,
            Name = sessionService.CurrentSession?.Name,
            IsPaused = sessionService.IsPaused,
            Items = new List<string>()
        });
    }
}

public sealed class SessionRemoveItemInput
{
    [Description("The item's name exactly as session_status lists it, e.g. \"West Plains Drifter (42391)'s texts\"")]
    public required string Item { get; init; }
}

[AutoRegister]
[SingleInstance]
public class SessionRemoveItemTool : McpTool<SessionRemoveItemInput, SessionStatusOutput>
{
    private readonly ISessionService sessionService;
    private readonly ISolutionItemNameRegistry nameRegistry;

    public SessionRemoveItemTool(ISessionService sessionService, ISolutionItemNameRegistry nameRegistry)
    {
        this.sessionService = sessionService;
        this.nameRegistry = nameRegistry;
    }

    public override string Name => "session_remove_item";
    public override string Description => "Removes one item from the ACTIVE editor session (like deleting it in the sessions panel) - the database is not changed. For a change that was recorded into the wrong session: remove it here, then record it again in the right one. Never remove items the user saved.";
    public override bool Mutating => true;

    protected override async Task<SessionStatusOutput> Execute(SessionRemoveItemInput input, CancellationToken token)
    {
        var current = sessionService.CurrentSession ?? throw new McpToolException("No session is open");
        WDE.Common.ISolutionItem? found = null;
        var names = new List<string>();
        foreach (var (item, _) in current.ToList())
        {
            var name = await nameRegistry.GetNameAsync(item);
            names.Add(name);
            if (found == null && name == input.Item)
                found = item;
        }
        if (found == null)
            throw new McpToolException($"No item '{input.Item}' in session '{current.Name}'. Items: {string.Join(" | ", names)}");
        sessionService.RemoveItem(found);
        var items = new List<string>();
        foreach (var (item, _) in current.ToList())
            items.Add(await nameRegistry.GetNameAsync(item));
        return new SessionStatusOutput
        {
            IsOpened = sessionService.IsOpened,
            Name = current.Name,
            IsPaused = sessionService.IsPaused,
            Items = items
        };
    }
}

public sealed class SessionOpenInput
{
    [Description("Name of an existing session (session_list shows them)")]
    public required string Name { get; init; }
}

[AutoRegister]
[SingleInstance]
public class SessionOpenTool : McpTool<SessionOpenInput, SessionStatusOutput>
{
    private readonly ISessionService sessionService;
    private readonly ISolutionItemNameRegistry nameRegistry;

    public SessionOpenTool(ISessionService sessionService, ISolutionItemNameRegistry nameRegistry)
    {
        this.sessionService = sessionService;
        this.nameRegistry = nameRegistry;
    }

    public override string Name => "session_open";
    public override string Description => "Re-opens an existing editor session by name (like picking it in the sessions panel), so further changes are recorded in it. Refused while another session is open (session_close it first).";
    public override bool Mutating => true;

    protected override async Task<SessionStatusOutput> Execute(SessionOpenInput input, CancellationToken token)
    {
        if (sessionService.IsOpened)
            throw new McpToolException($"Session '{sessionService.CurrentSession?.Name}' is open - session_close it first.");
        var matches = sessionService.Where(s => s.Name == input.Name).ToList();
        if (matches.Count == 0)
            throw new McpToolException($"No session named '{input.Name}'. Sessions: {string.Join(" | ", sessionService.Select(s => s.Name))}");
        if (matches.Count > 1)
            throw new McpToolException($"{matches.Count} sessions are named '{input.Name}' - open it in the sessions panel.");
        sessionService.Open(matches[0]);
        sessionService.Save();
        var items = new List<string>();
        foreach (var (item, _) in sessionService.CurrentSession?.ToList() ?? new())
            items.Add(await nameRegistry.GetNameAsync(item));
        return new SessionStatusOutput
        {
            IsOpened = sessionService.IsOpened,
            Name = sessionService.CurrentSession?.Name,
            IsPaused = sessionService.IsPaused,
            Items = items
        };
    }
}

public sealed class SessionListOutput
{
    public required List<string> Sessions { get; init; }
    [Description("File name of each session, same order - unique even when two sessions share a name")]
    public required List<string> Files { get; init; }
    public string? Current { get; init; }
}

[AutoRegister]
[SingleInstance]
public class SessionListTool : McpTool<EmptyInput, SessionListOutput>
{
    private readonly ISessionService sessionService;
    public SessionListTool(ISessionService sessionService) => this.sessionService = sessionService;

    public override string Name => "session_list";
    public override string Description => "Lists the editor's sessions (names) and which one is open.";

    protected override Task<SessionListOutput> Execute(EmptyInput input, CancellationToken token) =>
        Task.FromResult(new SessionListOutput
        {
            Sessions = sessionService.Select(s => s.Name).ToList(),
            Files = sessionService.Select(s => s.FileName).ToList(),
            Current = sessionService.CurrentSession?.Name
        });
}

public sealed class SessionDeleteInput
{
    [Description("File name of the session (session_list 'files'), e.g. Westfall_-_26290_Secrets_of_the_Tower_03.sql")]
    public required string File { get; init; }
}

[AutoRegister]
[SingleInstance]
public class SessionDeleteTool : McpTool<SessionDeleteInput, SessionListOutput>
{
    private readonly ISessionService sessionService;
    public SessionDeleteTool(ISessionService sessionService) => this.sessionService = sessionService;

    public override string Name => "session_delete";
    public override string Description => "Deletes a session that is NOT open, like the sessions panel does (it moves to the deleted sessions, the user can restore it). The database is not changed. Only when the user asks for it.";
    public override bool Mutating => true;

    protected override Task<SessionListOutput> Execute(SessionDeleteInput input, CancellationToken token)
    {
        var stub = sessionService.FirstOrDefault(s => s.FileName == input.File)
                   ?? throw new McpToolException($"No session file '{input.File}'. Files: {string.Join(" | ", sessionService.Select(s => s.FileName))}");
        if (sessionService.CurrentSession?.FileName == stub.FileName)
            throw new McpToolException("This session is open - session_close it first.");
        var wasOpen = sessionService.IsOpened;
        try
        {
            sessionService.ForgetSession(stub);
        }
        catch (Exception e)
        {
            Console.WriteLine("session_delete: reopening a session failed: " + e.Message);
        }
        // ForgetSession opens the first session when none was open - keep the previous state
        if (!wasOpen && sessionService.IsOpened)
            sessionService.Open(null);
        sessionService.Save();
        return Task.FromResult(new SessionListOutput
        {
            Sessions = sessionService.Select(s => s.Name).ToList(),
            Files = sessionService.Select(s => s.FileName).ToList(),
            Current = sessionService.CurrentSession?.Name
        });
    }
}
