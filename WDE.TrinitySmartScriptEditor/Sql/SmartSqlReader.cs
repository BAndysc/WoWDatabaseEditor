using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Module.Attributes;
using WDE.SmartScriptEditor;
using WDE.SmartScriptEditor.Data;
using WDE.SmartScriptEditor.Editor;
using WDE.SmartScriptEditor.Models;
using WDE.SqlInterpreter.Changes;
using WDE.TrinitySmartScriptEditor.Mcp;

namespace WDE.TrinitySmartScriptEditor.Sql;

/// <summary>The smart scripts of SQL. What is wrong in them is found by smart_sql_validate, which looks at all of them together.</summary>
[AutoRegisterToParentScope]
[SingleInstance]
public class SmartSqlReader(Lazy<ISmartScriptDatabaseProvider> scripts,
    Lazy<ISmartFactory> smartFactory,
    Lazy<ISmartDataManager> smartDataManager,
    Lazy<IEditorFeatures> editorFeatures,
    Lazy<ISmartScriptImporter> importer) : ISqlScriptReader
{
    /// <summary>The arguments of the tool, with what smart_script_get returns as the script.</summary>
    private readonly record struct Arguments(int EntryOrGuid, string ScriptType, McpScript Script);

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    public async Task<IReadOnlyList<SqlScript>> Read(SqlChanges sql, CancellationToken token)
    {
        var content = SmartSqlContent.Read(sql);
        var result = new List<SqlScript>();
        foreach (var key in content.Scripts.Keys)
        {
            token.ThrowIfCancellationRequested();
            var lines = content.ScriptAfter(key, await scripts.Value.GetScriptFor(0, key.EntryOrGuid, key.Type));
            if (lines.Count == 0)
                continue;
            List<IConditionLine> conditions = [.. content.Conditions.Where(c => c.SourceType == SmartConstants.ConditionSourceSmartScript && c.SourceEntry == key.EntryOrGuid && c.SourceId == (int)key.Type)];
            conditions.AddRange((await scripts.Value.GetConditionsForScript(0, key.EntryOrGuid, key.Type)).Where(c => !content.DeletesConditionsOf(key, (int)c.SourceGroup - SmartSqlConditionChecks.GroupOffset)));
            var script = new SmartScript(new SmartScriptSolutionItem(key.EntryOrGuid, key.Type), smartFactory.Value, smartDataManager.Value, McpEmptyMessageBoxService.Instance, editorFeatures.Value, importer.Value);
            await importer.Value.Import(script, true, lines, conditions, null);
            var arguments = new Arguments(key.EntryOrGuid, key.Type.ToString(), SmartScriptMcpModel.ToJsonModel(script, smartDataManager.Value, editorFeatures.Value));
            result.Add(new SqlScript(key.ToString(), "smart_script_update", JsonSerializer.SerializeToElement(arguments, Options), []));
        }
        return result;
    }
}
