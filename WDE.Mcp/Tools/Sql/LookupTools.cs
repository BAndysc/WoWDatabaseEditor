using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.Common.Services.Mcp;
using WDE.Module.Attributes;

namespace WDE.Mcp.Tools.Sql;

// ---- text_search -----------------------------------------------------------------------------------

public sealed class TextSearchInput
{
    [Description("Text to find (case-insensitive substring; * is a wildcard). Use a distinctive fragment: sniffed lines contain the player's name where the database has $N")]
    public required string Text { get; init; }
    [Description("Max matches per table (default 20)")]
    public int LimitPerTable { get; init; } = 20;
}

public sealed class TextMatchDto
{
    public required string Table { get; init; }
    [Description("Primary key column = value")]
    public required Dictionary<string, object?> Key { get; init; }
    public required string Column { get; init; }
    public required string Text { get; init; }
}

public sealed class TextSearchOutput
{
    public required List<string> SearchedTables { get; init; }
    public required List<TextMatchDto> Matches { get; init; }
    [Description("What was not searched, and why. Omitted = nothing was left out")]
    public string? Note { get; init; }
}

[AutoRegister]
[SingleInstance]
public class TextSearchTool : SqlToolBase<TextSearchInput, TextSearchOutput>
{
    private const string BroadcastTexts = "broadcast_text";

    // every table that holds texts NPCs say or show, across the supported cores - only the existing ones are searched
    private static readonly string[] CandidateTables =
    {
        BroadcastTexts, "creature_text", "dbscript_string", "creature_ai_texts", "script_texts", "custom_texts",
        "gossip_texts", "npc_text", "gossip_menu_option", "page_text", "quest_template", "quest_offer_reward",
        "quest_request_items", "quest_details", "quest_greeting", "points_of_interest"
    };

    public TextSearchTool(IMySqlExecutor worldExecutor, IMySqlHotfixExecutor hotfixExecutor)
        : base(worldExecutor, hotfixExecutor) { }

    public override string Name => "text_search";
    public override string Description => "Finds which database texts contain a given text (e.g. a line an NPC says in a sniff) across all text tables of the connected world database and the hotfix database where connected (broadcast_text - on TrinityCore master it is in the hotfix database, reported as hotfix.broadcast_text -, creature_text, dbscript_string, creature_ai_texts, script_texts, npc_text, gossip, quest and page texts...). Returns the table, the row's primary key and the matching column - the id to use in a script instead of a new text.";

    protected override async Task<TextSearchOutput> Execute(TextSearchInput input, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(input.Text))
            throw new McpToolException("Text is empty");
        var searched = new List<string>();
        var matches = new List<TextMatchDto>();
        var isHotfixConnected = true;
        // the world database, and the hotfix one where it is connected (TrinityCore master keeps broadcast_text there)
        foreach (var kind in new[] { McpDatabaseKind.World, McpDatabaseKind.Hotfix })
        {
            (Func<string, Task<IDatabaseSelectResult>> select, Func<string, Task> execute, Func<Task<IList<string>>> tables, Func<string, Task<IList<MySqlDatabaseColumn>>> columns) executor;
            try
            {
                executor = Executor(kind);
            }
            catch (McpToolException) when (kind == McpDatabaseKind.Hotfix)
            {
                isHotfixConnected = false;
                continue;
            }
            var prefix = kind == McpDatabaseKind.Hotfix ? "hotfix." : "";
            await SearchDatabase(executor, prefix, input, searched, matches, token);
        }
        return new TextSearchOutput
        {
            SearchedTables = searched, Matches = matches,
            Note = searched.Exists(table => table.EndsWith(BroadcastTexts, StringComparison.Ordinal)) ? null
                : $"{BroadcastTexts} was not searched: the world database does not have it, and {(isHotfixConnected ? "the hotfix database neither" : "no hotfix database is connected (TrinityCore master has it there)")}"
        };
    }

    private async Task SearchDatabase((Func<string, Task<IDatabaseSelectResult>> select, Func<string, Task> execute, Func<Task<IList<string>>> tables, Func<string, Task<IList<MySqlDatabaseColumn>>> columns) executor,
        string prefix, TextSearchInput input, List<string> searched, List<TextMatchDto> matches, CancellationToken token)
    {
        var existing = (await GuardDatabaseErrors(() => executor.tables())).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var pattern = "%" + EscapeLike(input.Text.Trim()).Replace("*", "%") + "%";
        var limit = Math.Clamp(input.LimitPerTable, 1, 200);

        foreach (var table in CandidateTables.Where(existing.Contains))
        {
            token.ThrowIfCancellationRequested();
            var columns = await GuardDatabaseErrors(() => executor.columns(table));
            var keys = columns.Where(c => c.PrimaryKey).Select(c => c.ColumnName).ToList();
            var texts = columns.Where(c => IsTextType(c.DatabaseType) && !c.ColumnName.Contains("comment", StringComparison.OrdinalIgnoreCase))
                .Select(c => c.ColumnName).ToList();
            if (texts.Count == 0)
                continue;
            searched.Add(prefix + table);
            var sb = new StringBuilder("SELECT ");
            sb.Append(string.Join(", ", keys.Concat(texts).Distinct().Select(c => $"`{c}`")));
            sb.Append($" FROM `{table}` WHERE ");
            sb.Append(string.Join(" OR ", texts.Select(c => $"`{c}` LIKE '{pattern}'")));
            sb.Append($" LIMIT {limit}");
            var result = await GuardDatabaseErrors(() => executor.select(sb.ToString()));
            var names = Enumerable.Range(0, result.Columns).Select(result.ColumnName).ToList();
            var needle = input.Text.Trim().Replace("*", "");
            foreach (var row in result)
            {
                var key = keys.ToDictionary(k => k, k => result.IsNull(row, names.IndexOf(k)) ? null : result.Value(row, names.IndexOf(k)));
                foreach (var column in texts)
                {
                    var index = names.IndexOf(column);
                    if (index < 0 || result.IsNull(row, index))
                        continue;
                    var value = Convert.ToString(result.Value(row, index)) ?? "";
                    if (!LikeMatches(value, input.Text.Trim()))
                        continue;
                    matches.Add(new TextMatchDto { Table = prefix + table, Key = key, Column = column, Text = value.Length > 400 ? value[..400] + "..." : value });
                }
            }
        }
    }

    private static bool IsTextType(string type)
    {
        type = type.ToLowerInvariant();
        return type.Contains("char") || type.Contains("text");
    }

    private static string EscapeLike(string text) =>
        text.Replace("\\", "\\\\\\\\").Replace("'", "''").Replace("%", "\\%").Replace("_", "\\_");

    // which of the row's text columns matched (the SQL OR only says the row did)
    private static bool LikeMatches(string value, string text)
    {
        var parts = text.Split('*', StringSplitOptions.RemoveEmptyEntries);
        int at = 0;
        foreach (var part in parts)
        {
            var found = value.IndexOf(part, at, StringComparison.OrdinalIgnoreCase);
            if (found < 0)
                return false;
            at = found + part.Length;
        }
        return true;
    }
}
