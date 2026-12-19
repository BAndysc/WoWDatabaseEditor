using System.Collections.Generic;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Services.QueryParser;
using WDE.Common.Services.QueryParser.Models;
using WDE.Common.Utils;
using WDE.Module.Attributes;
using WDE.SmartScriptEditor;

namespace WDE.TrinitySmartScriptEditor.Providers;

public class SmartScriptQueryParser : IQueryParserProvider
{
    // conditions of SmartScript events: SourceTypeOrReferenceId 22, SourceEntry = entryorguid, SourceId = source_type.
    // The script's item regenerates them (the exporter writes DELETE + INSERT of the script's conditions).
    private const long SmartEventConditionSource = 22;

    public Task<bool> ParseDelete(DeleteQuery query, IQueryParsingContext context)
    {
        if (query.TableName == DatabaseTable.WorldTable("conditions"))
            return Task.FromResult(ProduceFromWhere(query, context, "SourceTypeOrReferenceId", SmartEventConditionSource, "SourceEntry", "SourceId"));

        if (query.TableName != DatabaseTable.WorldTable("smart_scripts"))
            return Task.FromResult(false);

        // a removed script is a change of that script as well (its item then generates the DELETE)
        ProduceFromWhere(query, context, null, 0, "entryorguid", "source_type");
        return Task.FromResult(true);
    }

    private static bool ProduceFromWhere(DeleteQuery query, IQueryParsingContext context, string? requiredColumn, long requiredValue,
        string entryColumn, string typeColumn)
    {
        bool any = false;
        foreach (var where in query.Where.Conditions)
        {
            if (requiredColumn != null)
            {
                var required = where.Columns.IndexOfIgnoreCase(requiredColumn);
                if (required == -1 || where.Values[required] is not long value || value != requiredValue)
                    return false;
            }
            var entry = where.Columns.IndexOfIgnoreCase(entryColumn);
            var type = where.Columns.IndexOfIgnoreCase(typeColumn);
            if (entry == -1 || type == -1 || where.Values[entry] is not long entryValue || where.Values[type] is not long typeValue)
                return false;
            context.ProduceItem(new SmartScriptSolutionItem((int)entryValue, (SmartScriptType)typeValue));
            any = true;
        }
        return any;
    }

    public async Task<bool> ParseInsert(InsertQuery query, IQueryParsingContext context)
    {
        if (query.TableName == DatabaseTable.WorldTable("conditions"))
            return ParseInsertConditions(query, context);

        if (query.TableName != DatabaseTable.WorldTable("smart_scripts"))
            return false;

        var entry = query.Columns.IndexOfIgnoreCase("entryorguid");
        var scriptSourceType = query.Columns.IndexOfIgnoreCase("source_type");

        if (entry == -1 || scriptSourceType == -1)
            return false;

        HashSet<(int, SmartScriptType)> pairs = new();
        foreach (var insert in query.Inserts)
        {
            if (insert[entry] is long entryValue &&
                insert[scriptSourceType] is long scriptSourceTypeValue)
            {
                pairs.Add(((int)entryValue, (SmartScriptType)scriptSourceTypeValue));
            }
        }
        
        foreach (var pair in pairs)
            context.ProduceItem(new SmartScriptSolutionItem(pair.Item1, pair.Item2));
        
        return true;
    }

    private static bool ParseInsertConditions(InsertQuery query, IQueryParsingContext context)
    {
        var sourceType = query.Columns.IndexOfIgnoreCase("SourceTypeOrReferenceId");
        var sourceEntry = query.Columns.IndexOfIgnoreCase("SourceEntry");
        var sourceId = query.Columns.IndexOfIgnoreCase("SourceId");
        if (sourceType == -1 || sourceEntry == -1 || sourceId == -1)
            return false;
        HashSet<(int, SmartScriptType)> pairs = new();
        foreach (var insert in query.Inserts)
        {
            // all rows must be SmartScript event conditions: a mixed insert is left to the other parsers
            if (insert[sourceType] is not long type || type != SmartEventConditionSource ||
                insert[sourceEntry] is not long entry || insert[sourceId] is not long id)
                return false;
            pairs.Add(((int)entry, (SmartScriptType)id));
        }
        foreach (var pair in pairs)
            context.ProduceItem(new SmartScriptSolutionItem(pair.Item1, pair.Item2));
        return pairs.Count > 0;
    }

    public Task<bool> ParseUpdate(UpdateQuery query, IQueryParsingContext context)
    {
        return Task.FromResult(query.TableName == DatabaseTable.WorldTable("smart_scripts"));
    }

    public void Finish(IQueryParsingContext context)
    {
    }
}