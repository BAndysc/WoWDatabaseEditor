using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Services.QueryParser;
using WDE.Common.Services.QueryParser.Models;
using WDE.Common.Sessions;
using WDE.LootEditor.Editor;
using WDE.LootEditor.Services;
using WDE.LootEditor.Solution.PerLootTemplate;
using WDE.Module.Attributes;

namespace WDE.LootEditor.Sessions;

/// <summary>Finds in SQL which rows of loot it changes.</summary>
[AutoRegister]
internal class LootQueryParser : IQueryParserProvider
{
    private const string NamesTable = "reference_loot_template_names";

    private readonly ISessionService sessionService;
    private readonly ILootEditorPreferences preferences;
    private readonly Dictionary<DatabaseTable, LootSourceType> tables = new();
    private readonly Dictionary<long, LootSourceType> conditionSources = new();

    // null: the whole loot
    private readonly Dictionary<(LootSourceType type, uint lootId), HashSet<long>?> changes = new();

    public LootQueryParser(ILootEditorFeatures features, ISessionService sessionService, ILootEditorPreferences preferences)
    {
        this.sessionService = sessionService;
        this.preferences = preferences;
        foreach (var type in features.SupportedTypes)
        {
            tables[features.GetTableNameFor(type)] = type;
            if (features.GetConditionSourceTypeFor(type) is var source and > 0)
                conditionSources[source] = type;
        }
    }

    public Task<bool> ParseDelete(DeleteQuery query, IQueryParsingContext context) =>
        Task.FromResult(query.Where.Conditions.All(c => Add(query.TableName, c.Columns, c.Values)));

    public Task<bool> ParseUpdate(UpdateQuery query, IQueryParsingContext context) =>
        Task.FromResult(query.Where.Conditions.All(c => Add(query.TableName, c.Columns, c.Values)));

    public Task<bool> ParseInsert(InsertQuery query, IQueryParsingContext context) =>
        Task.FromResult(query.Inserts.All(row => Add(query.TableName, query.Columns, row)));

    private bool Add(DatabaseTable table, IReadOnlyList<string> columns, IReadOnlyList<object?> values)
    {
        long? Value(string column)
        {
            for (int i = 0; i < columns.Count; ++i)
                if (columns[i].Equals(column, StringComparison.OrdinalIgnoreCase))
                    return values[i] as long?;
            return null;
        }

        if (tables.TryGetValue(table, out var type))
            return Add(type, Value("entry"), Value("item"));

        if (table == DatabaseTable.WorldTable(NamesTable))
        {
            if (Value("entry") is not { } named)
                return false;
            changes.TryAdd((LootSourceType.Reference, (uint)named), new HashSet<long>());
            return true;
        }

        return table == DatabaseTable.WorldTable("conditions") &&
               Value("SourceTypeOrReferenceId") is { } source &&
               conditionSources.TryGetValue(source, out type) &&
               Add(type, Value("SourceGroup"), Value("SourceEntry"));
    }

    private bool Add(LootSourceType type, long? lootId, long? item)
    {
        if (lootId is not { } id)
            return false;

        var key = (type, (uint)id);
        if (item is not { } number)
            changes[key] = null;
        else if (!changes.TryGetValue(key, out var items))
            changes[key] = new HashSet<long> { number };
        else
            items?.Add(number);
        return true;
    }

    public void Finish(IQueryParsingContext context)
    {
        foreach (var ((type, lootId), items) in changes)
        {
            var item = new LootTemplateSolutionItem(type, lootId, preferences.SessionsHaveWholeLoot ? null : items);
            context.ProduceItem(item.Merge(sessionService.Find(item) as LootTemplateSolutionItem));
        }
    }
}
