using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Utils;
using WDE.PacketViewer.Extraction.Drafts.Models;
using WDE.PacketViewer.Extraction.Verification;

namespace WDE.PacketViewer.Mcp.SniffEvents;

/// <summary>Finds the scripts of a CMaNGOS database which say some texts, one kind of script after the other.</summary>
/// <param name="executor">asks the world database</param>
/// <param name="tables">of the scripts to look into</param>
/// <param name="maxScripts">so many of each text are enough</param>
internal sealed class MangosTextFinder(IMySqlExecutor executor, IReadOnlyList<DbScriptTable> tables, int maxScripts)
{
    /// <summary>How many texts a talk command, and a text action of EventAI have.</summary>
    private const int TextsOfCommand = 4, TextsOfAction = 3;

    private readonly TextUsages result = new();
    /// <summary>The texts by the ids of their broadcast texts: the same text can have several, any of them can be the one which is used.</summary>
    private readonly Dictionary<long, string> textOf = new();
    /// <summary>The ids of the texts by the random template which has them.</summary>
    private readonly Dictionary<long, List<long>> ofTemplate = new();

    public async Task<TextUsages> Find(IReadOnlyCollection<string> texts)
    {
        if (texts.Count > 0)
            await ReadBroadcastTexts(texts);
        if (textOf.Count == 0)
            return result;
        var ids = string.Join(", ", textOf.Keys);
        await ReadTemplates(ids);
        await FindInDbScripts(ids);
        await FindInTextActions(ids);
        await FindInTemplateActions(ids);
        return result;
    }

    private async Task ReadBroadcastTexts(IReadOnlyCollection<string> texts)
    {
        // (some texts of the database have a line break at the end which was not seen, or the other way round)
        var wanted = texts.ToLookup(text => text.TrimEnd());
        var list = string.Join(", ", texts.Concat(wanted.SelectMany(w => new[] { w.Key, w.Key + "\n", w.Key + "\r\n" })).Distinct().Select(t => t.ToSqlEscapeString()));
        var rows = await executor.ExecuteSelectSql($"SELECT `Id`, `Text`, `Text1` FROM `broadcast_text` WHERE `Text` IN ({list}) OR `Text1` IN ({list}) ORDER BY `Id`");
        foreach (var row in rows)
        {
            var id = Convert.ToInt64(rows.Value(row, 0));
            AddText(id, rows.Value(row, 1) as string);
            AddText(id, rows.Value(row, 2) as string);
        }

        void AddText(long id, string? text)
        {
            if (string.IsNullOrEmpty(text) || !wanted.Contains(text.TrimEnd()))
                return;
            var seen = wanted[text.TrimEnd()];
            var same = seen.Contains(text) ? text : seen.First();
            textOf[id] = same;
            result.Add(same, (uint)id);
        }
    }

    private async Task ReadTemplates(string ids)
    {
        var rows = await executor.ExecuteSelectSql($"SELECT `id`, `target_id` FROM `dbscript_random_templates` WHERE `type` = {(int)RandomTemplate.Text} AND `target_id` IN ({ids})");
        foreach (var row in rows)
        {
            var template = Convert.ToInt64(rows.Value(row, 0));
            if (!ofTemplate.TryGetValue(template, out var texts))
                texts = ofTemplate[template] = [];
            texts.Add(Convert.ToInt64(rows.Value(row, 1)));
        }
    }

    /// <summary>A talk command says one of its texts, or a text of its random template.</summary>
    private async Task FindInDbScripts(string ids)
    {
        const int template = 2, firstText = 3;
        var usesTemplate = OrTemplate("datalong");
        var rows = await executor.ExecuteSelectSql(string.Join(" UNION ALL ", tables.Select(table =>
            $"SELECT {(int)table}, `id`, `datalong`, `dataint`, `dataint2`, `dataint3`, `dataint4` FROM `{table.TableName()}` WHERE `command` = {(int)DbScriptCommand.Talk} AND " +
            $"(`dataint` IN ({ids}) OR `dataint2` IN ({ids}) OR `dataint3` IN ({ids}) OR `dataint4` IN ({ids}){usesTemplate})")));
        foreach (var row in rows)
        {
            var script = new SniffScriptUse((DbScriptTable)Convert.ToInt32(rows.Value(row, 0)), Convert.ToInt64(rows.Value(row, 1)));
            AddTemplate(Convert.ToInt64(rows.Value(row, template)), script);
            for (int i = 0; i < TextsOfCommand; ++i)
                Add(Convert.ToInt64(rows.Value(row, firstText + i)), script);
        }
    }

    private async Task FindInTextActions(string ids)
    {
        var rows = await executor.ExecuteSelectSql(OfEachAction(i =>
            $"SELECT `creature_id`, `action{i}_param1`, `action{i}_param2`, `action{i}_param3` FROM `creature_ai_scripts` WHERE `action{i}_type` = {(int)EventAiActionType.Text} AND " +
            $"(`action{i}_param1` IN ({ids}) OR `action{i}_param2` IN ({ids}) OR `action{i}_param3` IN ({ids}))"));
        foreach (var row in rows)
            for (int i = 1; i <= TextsOfAction; ++i)
                Add(Convert.ToInt64(rows.Value(row, i)), OfCreature(rows.Value(row, 0)));
    }

    /// <summary>The other text action has a text or a template of them.</summary>
    private async Task FindInTemplateActions(string ids)
    {
        var rows = await executor.ExecuteSelectSql(OfEachAction(i =>
            $"SELECT `creature_id`, `action{i}_param1`, `action{i}_param3` FROM `creature_ai_scripts` WHERE `action{i}_type` = {(int)EventAiActionType.TextOfTemplate} AND " +
            $"(`action{i}_param1` IN ({ids}){OrTemplate($"action{i}_param3")})"));
        foreach (var row in rows)
            if (!AddTemplate(Convert.ToInt64(rows.Value(row, 2)), OfCreature(rows.Value(row, 0))))
                Add(Convert.ToInt64(rows.Value(row, 1)), OfCreature(rows.Value(row, 0)));
    }

    private static SniffScriptUse OfCreature(object? entry) => new(null, Convert.ToInt64(entry));

    private static string OfEachAction(Func<int, string> select) => string.Join(" UNION ALL ", Enumerable.Range(1, EventAiEvent.MaxActions).Select(select));

    /// <returns>the end of a condition, empty when no template has the texts</returns>
    private string OrTemplate(string column) => ofTemplate.Count > 0 ? $" OR `{column}` IN ({string.Join(", ", ofTemplate.Keys)})" : "";

    /// <returns>false = there is no such template with one of the texts</returns>
    private bool AddTemplate(long template, SniffScriptUse script)
    {
        if (!ofTemplate.TryGetValue(template, out var texts))
            return false;
        foreach (var id in texts)
            Add(id, script);
        return true;
    }

    private void Add(long id, SniffScriptUse script)
    {
        if (textOf.TryGetValue(id, out var text) && result.Of(text)!.Scripts is var found && found.Count < maxScripts && !found.Contains(script))
            found.Add(script);
    }
}
