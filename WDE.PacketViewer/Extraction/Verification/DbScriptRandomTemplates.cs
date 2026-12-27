using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction.Drafts.Models;

namespace WDE.PacketViewer.Extraction.Verification;

/// <summary>What the targets of a row of dbscript_random_templates are.</summary>
public enum RandomTemplate
{
    Text = 0,
    Relay = 1
}

public static class DbScriptRandomTemplates
{
    /// <summary>The texts or relays of a template, one of them is chosen.</summary>
    public static async Task<IReadOnlyList<long>> TargetsOf(this IMySqlExecutor executor, RandomTemplate type, long template)
    {
        var rows = await executor.ExecuteSelectSql($"SELECT `target_id` FROM `dbscript_random_templates` WHERE `id` = {template} AND `type` = {(int)type}");
        return rows.Select(row => Convert.ToInt64(rows.Value(row, 0))).ToList();
    }

    public static async Task<bool> ExistsCondition(this IMySqlExecutor executor, long condition) =>
        (await executor.ExecuteSelectSql($"SELECT `condition_entry` FROM `conditions` WHERE `condition_entry` = {condition}")).Rows > 0;

    /// <summary>The texts of a text action of EventAI, one of them is said.</summary>
    public static async Task<IReadOnlyList<long>> TextIdsOf(this IMySqlExecutor executor, EventAiAction action)
    {
        const int text = 0, template = 2;
        if (action.Id == EventAiActionType.Text)
            return [.. action.Params.Where(p => p != 0)];
        if (action.Params[template] != 0)
            return await executor.TargetsOf(RandomTemplate.Text, action.Params[template]);
        return action.Params[text] != 0 ? [action.Params[text]] : [];
    }

    /// <summary>The relays which an action of EventAI starts, one of them.</summary>
    public static async Task<IReadOnlyList<long>> RelaysOf(this IMySqlExecutor executor, EventAiAction action)
    {
        const int relay = 0;
        if (action.Id != EventAiActionType.StartRelayScript || action.Params[relay] == 0)
            return [];
        // a negative one is a random template
        return action.Params[relay] > 0 ? [action.Params[relay]] : await executor.TargetsOf(RandomTemplate.Relay, -action.Params[relay]);
    }

    /// <summary>Both genders of a broadcast text. Empty = there is no such text.</summary>
    public static async Task<IReadOnlyList<string>> TextsOf(this IDatabaseProvider database, long id) =>
        id > 0 && await database.GetBroadcastTextByIdAsync((uint)id) is { } text ? [.. new[] { text.Text, text.Text1 }.OfType<string>().Where(t => t.Length > 0).Distinct()] : [];
}
