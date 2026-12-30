using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.Common.Services.QueryParser;
using WDE.Common.Services.QueryParser.Models;
using WDE.Common.Sessions;
using WDE.Common.Utils;
using WDE.DatabaseEditors.Data.Interfaces;
using WDE.DatabaseEditors.Data.Structs;
using WDE.DatabaseEditors.Loaders;
using WDE.DatabaseEditors.Models;
using WDE.DatabaseEditors.Solution;
using WDE.Module.Attributes;

namespace WDE.DatabaseEditors.Services;

[AutoRegister]
public class GenericTableQueryParserProvider : IQueryParserProvider
{
    private readonly ITableDefinitionProvider tableDefinitionProvider;
    private readonly IDatabaseTableDataProvider loader;
    private readonly ISessionService sessionService;

    private Dictionary<DatabaseTable, DatabaseTableSolutionItem> byTable = new();
    private Dictionary<DatabaseTable, List<DatabaseKey>> byTableToDelete = new();
    // multi record keys this query deletes or inserts: the item exports their conditions too
    private readonly HashSet<(DatabaseTable table, DatabaseKey key)> multiRecordKeys = new();
    private Dictionary<(DatabaseTable, DatabaseKey), DatabaseTableSolutionItem> byTableKey = new();
    // whole rows of these are in the session, a later UPDATE adds nothing
    private readonly HashSet<(DatabaseTable table, DatabaseKey key)> insertedKeys = new();
    
    public GenericTableQueryParserProvider(ITableDefinitionProvider tableDefinitionProvider,
        IDatabaseTableDataProvider loader,
        ISessionService sessionService)
    {
        this.tableDefinitionProvider = tableDefinitionProvider;
        this.loader = loader;
        this.sessionService = sessionService;
    }

    /// <summary>More rows of one condition don't fit into a session.</summary>
    private const int MostRows = 1000;

    /// <summary>With the name of the table: the definition can join others which have the same columns.</summary>
    private static string ConditionOf(DatabaseTable table, EqualityWhereCondition condition) =>
        condition.Columns.Length > 0 && condition.Values.All(v => v is long) && !condition.Columns.Any(c => c.Contains('.'))
            ? string.Join(" AND ", condition.Columns.Select((column, i) => $"`{table.Table}`.`{column}` = {condition.Values[i]}"))
            : condition.RawSql;

    private async Task<IList<DatabaseKey>> TryEvaluateKeys(DatabaseTableDefinitionJson definition,
        DatabaseForeignTableJson? foreign, 
        DatabaseTable table,
        EqualityWhereCondition condition,
        IQueryParsingContext context)
    {
        List<DatabaseKey> keys = new();
        if (TryBuildKey(definition, foreign, condition, out var key))
        {
            keys.Add(key);
            return keys;
        }
        else if (definition.RecordMode == RecordMode.SingleRow)
        {
            var result = await loader.Load(definition.Id, ConditionOf(table, condition), 0, MostRows, null);
            if (result == null)
                return keys;
            if (result.Entities.Count == MostRows)
            {
                context.AddError($"Finding keys for table {definition.TableName} with condition '" + condition.RawSql + "' returned more than " + MostRows + " rows, skipping");
                return keys;
            }
            keys.AddRange(result.Entities.Select(e => e.Key));
            return keys;
        }
        return keys;
    }

    private bool TryBuildKey(DatabaseTableDefinitionJson definition, DatabaseForeignTableJson? foreign, EqualityWhereCondition condition, out DatabaseKey key)
    {
        key = default;
        if (condition.Columns.Length != definition.GroupByKeys.Count ||
            definition.GroupByKeys.Count == 0)
            return false;

        List<long>? values = null;
        foreach (var groupBy in (foreign?.ForeignKeys ?? definition.GroupByKeys))
        {
            int index = condition.Columns.IndexIf(x => x.Equals(groupBy.ColumnName, StringComparison.InvariantCultureIgnoreCase));
            if (index == -1)
                return false;
            var value = condition.Values[index];
            if (value is not long l)
                return false;
            if (definition.GroupByKeys.Count == 1)
            {
                key = new DatabaseKey(l);
                return true;
            }
            values = values ?? new();
            values.Add(l);
        }

        key = new DatabaseKey(values!);
        return true;
    }

    public async Task<bool> ParseDelete(DeleteQuery deleteQuery, IQueryParsingContext context)
    {
        if (deleteQuery.TableName == DatabaseTable.WorldTable("conditions"))
            return await ParseDeleteConditions(deleteQuery, context);

        var defi = tableDefinitionProvider.GetDefinitionByTableName(deleteQuery.TableName);
        if (defi == null)
        {
            // creature_addon of creature: the row belongs to the main table's item (the editors' save of a creature
            // emits DELETE creature_addon + DELETE creature + INSERTs)
            defi = tableDefinitionProvider.GetDefinitionByForeignTableName(deleteQuery.TableName);
            if (defi?.ForeignTableByName?.TryGetValue(deleteQuery.TableName.Table, out var foreignTable) ?? false)
                return await ParseDeleteForeign(defi, foreignTable, deleteQuery, context);
            return false;
        }

        if (defi.RecordMode == RecordMode.SingleRow)
        {
            foreach (var condition in deleteQuery.Where.Conditions)
            {
                var keys = await TryEvaluateKeys(defi, null, deleteQuery.TableName, condition, context);
                foreach (var key in keys)
                {
                    if (key.Count != defi.GroupByKeys.Count)
                        continue;
                    // only a row that exists RIGHT NOW is a session deletion - a DELETE of a
                    // never-existing row (e.g. the defensive delete before this query's own
                    // INSERT) must not surface in the session output. This means callers must
                    // parse BEFORE executing the query, never after.
                    var old = await loader.Load(defi.Id, null,null,null, new[]{key});
                    if (old != null && old.Entities.Count > 0)
                    {
                        if (!byTableToDelete.TryGetValue(defi.Id, out var toDelete))
                            toDelete = byTableToDelete[defi.Id] = new();

                        toDelete.Add(key);
                    }
                }
            }
        }
        else if (defi.RecordMode == RecordMode.MultiRecord)
        {
            foreach (var condition in deleteQuery.Where.Conditions)
            {
                if (!TryBuildKey(defi, null, condition, out var key))
                    continue;
                if (key.Count != defi.GroupByKeys.Count)
                    continue;
                multiRecordKeys.Add((defi.Id, key));
                var item = new DatabaseTableSolutionItem(defi.Id, defi.IgnoreEquality);
                item.Entries.Add(new SolutionItemDatabaseEntity(key, false, false));
                context.ProduceItem(item);
            }
        }

        return true;
    }

    private async Task<bool> ParseDeleteConditions(DeleteQuery deleteConditions, IQueryParsingContext context)
    {
        foreach (var where in deleteConditions.Where.Conditions)
        {
            if (!await TryProduceConditionsOwner(where.Columns, where.Values, context))
                return false;
        }

        return true;
    }

    // The item which exports the conditions of this source: the conditions-only table of the source type, or the table
    // whose rows own the conditions (gossip_menu_option, phase_area...).
    private async Task<bool> TryProduceConditionsOwner(IReadOnlyList<string> columns, IReadOnlyList<object?> values, IQueryParsingContext context)
    {
        long? Value(string column)
        {
            for (int i = 0; i < columns.Count; ++i)
                if (columns[i].Equals(column, StringComparison.OrdinalIgnoreCase))
                    return values[i] as long?;
            return null;
        }

        if (Value("SourceTypeOrReferenceId") is not { } sourceType)
            return false;

        var sourceGroup = Value("SourceGroup");
        var sourceEntry = Value("SourceEntry");
        var sourceId = Value("SourceId");

        long? SourceValueOf(DatabaseConditionReferenceJson condition, ColumnFullName column)
        {
            if (condition.SourceEntryColumn == column)
                return sourceEntry;
            if (condition.SourceGroupColumn is { IsAbs: false } group && group.Name == column)
                return sourceGroup;
            if (condition.SourceIdColumn == column)
                return sourceId;
            return null;
        }

        foreach (var defi in tableDefinitionProvider.Definitions)
        {
            if (defi.Condition is not { } condition || condition.SourceType != sourceType || defi.GroupByKeys.Count != 1)
                continue;

            if (SourceValueOf(condition, defi.GroupByKeys[0]) is not { } keyValue)
                continue;

            var key = new DatabaseKey(keyValue);
            if (defi.IsOnlyConditionsTable == OnlyConditionMode.IgnoreTableCompletely)
            {
                context.ProduceItem(new DatabaseTableSolutionItem(key, false, true, defi.Id, false));
                return true;
            }

            if (defi.RecordMode != RecordMode.MultiRecord)
                continue;

            if (multiRecordKeys.Contains((defi.Id, key)))
                return true;

            // conditions are exported with their row, so without the row the item would lose them
            var rows = await loader.Load(defi.Id, null, null, null, new[] { key });
            if (rows == null || !rows.Entities.Any(row => row.ExistInDatabase && defi.PrimaryKey.All(column =>
                    SourceValueOf(condition, column) is not { } expected ||
                    row.GetCell(column) is DatabaseField<long> cell && cell.Current.Value == expected)))
                continue;

            var item = new DatabaseTableSolutionItem(defi.Id, defi.IgnoreEquality);
            item.Entries.Add(new SolutionItemDatabaseEntity(key, false, false));
            context.ProduceItem(item);
            return true;
        }

        return false;
    }

    public async Task<bool> ParseInsert(InsertQuery query, IQueryParsingContext context)
    {
        if (query.TableName == DatabaseTable.WorldTable("conditions"))
            return await ParseInsertConditions(query, context);

        var defi = tableDefinitionProvider.GetDefinitionByTableName(query.TableName);
        if (defi == null)
        {
            // INSERT [IGNORE] INTO creature_template_addon: the generator's update of creature_template's foreign
            // columns (makes sure the row exists, then UPDATEs it)
            defi = tableDefinitionProvider.GetDefinitionByForeignTableName(query.TableName);
            if (defi?.ForeignTableByName?.TryGetValue(query.TableName.Table, out var foreignTable) ?? false)
                return await ParseInsertForeign(defi, foreignTable, query, context);
            return false;
        }

        var keyIndices = defi.GroupByKeys.Select(key => query.Columns.IndexOf(key.ColumnName)).ToList();
        if (keyIndices.Count != defi.GroupByKeys.Count)
            return false;

        if (defi.RecordMode == RecordMode.SingleRow)
        {
            DatabaseTableSolutionItem? existing = null;
            if (!byTable.TryGetValue(defi.Id, out existing))
            {
                var phantom = new DatabaseTableSolutionItem(defi.Id, defi.IgnoreEquality);
                existing = (sessionService.CurrentSession?.Find(phantom) as DatabaseTableSolutionItem) ?? phantom;
                context.ProduceItem(existing);
                byTable[defi.Id] = existing;
            }
            foreach (var line in query.Inserts)
            {
                var key = new DatabaseKey(keyIndices.Select(index => line[index]).Select(x => (long)x));
                insertedKeys.Add((defi.Id, key));
                if (existing.Entries.All(x => x.Key != key))
                    existing.Entries.Add(new SolutionItemDatabaseEntity(key, false, false));
                if (byTableToDelete.TryGetValue(defi.Id, out var toDelete))
                    toDelete.Remove(key);
            }
        }
        else
        {
            Debug.Assert(keyIndices.Count == 1);
            foreach (var line in query.Inserts)
            {
                if (line[keyIndices[0]] is not long lkey)
                    continue;
                multiRecordKeys.Add((defi.Id, new DatabaseKey(lkey)));
                insertedKeys.Add((defi.Id, new DatabaseKey(lkey)));
                var item = new DatabaseTableSolutionItem(defi.Id, defi.IgnoreEquality);
                item.Entries.Add(new SolutionItemDatabaseEntity(new DatabaseKey(lkey), false, false));
                context.ProduceItem(item);
            }
        }

        return true;
    }

    private async Task<bool> ParseInsertConditions(InsertQuery query, IQueryParsingContext context)
    {
        foreach (var insert in query.Inserts)
        {
            if (!await TryProduceConditionsOwner(query.Columns, insert, context))
                return false;
        }

        return true;
    }

    public async Task<bool> ParseUpdate(UpdateQuery query, IQueryParsingContext context)
    {
        var defi = tableDefinitionProvider.GetDefinitionByTableName(query.TableName);
        DatabaseForeignTableJson? foreignTable = null;
        if (defi == null)
        {
            defi = tableDefinitionProvider.GetDefinitionByForeignTableName(query.TableName);
            if (defi?.ForeignTableByName?.TryGetValue(query.TableName.Table, out var foreignTable_) ?? false)
                foreignTable = foreignTable_;
        }

        if (defi == null)
            return false;
        
        foreach (var condition in query.Where.Conditions)
        {
            var keys = await TryEvaluateKeys(defi, null, query.TableName, condition, context);
            foreach (var key in keys)
            {
                if (foreignTable == null && insertedKeys.Contains((defi.Id, key)))
                    continue;

                var old = await loader.Load(defi.Id, null,null,null, new[]{key});
                if (old == null || old.Entities.Count != 1 || !old.Entities[0].ExistInDatabase)
                {
                    context.AddError($"{defi.TableName} where {defi.TablePrimaryKeyColumnName} = {key} not found, no update");
                    continue;
                }

                var originals = OriginalsOf(defi, key, context);
                var tableName = query.TableName.Table == defi.TableName ? null : query.TableName.Table;
                foreach (var upd in query.Updates)
                {
                    var cell = old.Entities[0].GetCell(new ColumnFullName(tableName, upd.ColumnName));
                    if (cell == null)
                        continue;
                    if (originals.Any(o => o.ColumnName == new ColumnFullName(tableName, upd.ColumnName)))
                        continue;
                    var original = new EntityOrigianlField()
                    {
                        ColumnName = new ColumnFullName(tableName, upd.ColumnName),
                        OriginalValue = cell.OriginalValue
                    };
                    originals.Add(original);
                }
            }
        }

        return true;
    }

    // the original values list of the row's entry in the table's session item (made/found here)
    private List<EntityOrigianlField> OriginalsOf(DatabaseTableDefinitionJson defi, DatabaseKey key, IQueryParsingContext context)
    {
        List<EntityOrigianlField> originals;
        if (defi.RecordMode == RecordMode.SingleRow)
        {
            DatabaseTableSolutionItem? existing = null;
            if (!byTable.TryGetValue(defi.Id, out existing))
            {
                var phantom = new DatabaseTableSolutionItem(defi.Id, defi.IgnoreEquality);
                existing = (sessionService.CurrentSession?.Find(phantom) as DatabaseTableSolutionItem) ?? phantom;
                context.ProduceItem(existing);
                byTable[defi.Id] = existing;
            }

            var entry = existing.Entries.FirstOrDefault(e => e.Key == key);
            if (entry == null)
            {
                entry = new(key, true, false);
                existing.Entries.Add(entry);
            }
            originals = entry.OriginalValues ??= new();
        }
        else
        {
            // one item per row for the whole query: UPDATE creature_template + INSERT IGNORE/UPDATE of its addon made
            // three items of the same entry, and the session kept the last one only (the template's changes were lost)
            if (!byTableKey.TryGetValue((defi.Id, key), out var item))
            {
                item = new DatabaseTableSolutionItem(defi.Id, defi.IgnoreEquality);
                item.Entries.Add(new SolutionItemDatabaseEntity(key, true, false));
                var savedItem = sessionService.Find(item);
                if (savedItem != null)
                    item = (DatabaseTableSolutionItem)savedItem.Clone();
                context.ProduceItem(item);
                byTableKey[(defi.Id, key)] = item;
            }

            originals = item.Entries[0].OriginalValues ??= new();
        }
        return originals;
    }

    // INSERT of a foreign table's row: a change of the main row's foreign columns, like ParseDeleteForeign
    private async Task<bool> ParseInsertForeign(DatabaseTableDefinitionJson defi, DatabaseForeignTableJson foreign,
        InsertQuery query, IQueryParsingContext context)
    {
        var keyIndices = foreign.ForeignKeys
            .Select(key => query.Columns.Select((c, i) => (c, i)).FirstOrDefault(x => string.Equals(x.c, key.ColumnName, StringComparison.OrdinalIgnoreCase), (null!, -1)).Item2)
            .ToList();
        if (keyIndices.Count != defi.GroupByKeys.Count || keyIndices.Any(i => i < 0))
            return false;
        var valueColumns = query.Columns
            .Where((_, i) => !keyIndices.Contains(i))
            .Select(c => new ColumnFullName(foreign.TableName, c))
            .ToList();
        foreach (var line in query.Inserts)
        {
            if (keyIndices.Any(i => line[i] is not long))
                continue;
            var key = new DatabaseKey(keyIndices.Select(i => (long)line[i]!));
            var old = await loader.Load(defi.Id, null, null, null, new[] { key });
            if (old == null || old.Entities.Count != 1 || !old.Entities[0].ExistInDatabase)
                continue;
            var originals = OriginalsOf(defi, key, context);
            foreach (var name in valueColumns)
            {
                if (originals.Any(o => o.ColumnName == name))
                    continue;
                var cell = old.Entities[0].GetCell(name);
                if (cell == null)
                    continue;
                originals.Add(new EntityOrigianlField { ColumnName = name, OriginalValue = cell.OriginalValue });
            }
        }
        return true;
    }

    // DELETE of a foreign table's row (creature_addon): a change of the main row's foreign columns. Nothing when the
    // main row does not exist (yet): its own INSERT makes the item.
    private async Task<bool> ParseDeleteForeign(DatabaseTableDefinitionJson defi, DatabaseForeignTableJson foreign,
        DeleteQuery deleteQuery, IQueryParsingContext context)
    {
        var columns = defi.Groups.SelectMany(g => g.Fields)
            .Where(f => f.ForeignTable == foreign.TableName && f.IsActualDatabaseColumn)
            .ToList();
        foreach (var condition in deleteQuery.Where.Conditions)
        {
            var keys = await TryEvaluateKeys(defi, foreign, deleteQuery.TableName, condition, context);
            foreach (var key in keys)
            {
                var old = await loader.Load(defi.Id, null, null, null, new[] { key });
                if (old == null || old.Entities.Count != 1 || !old.Entities[0].ExistInDatabase)
                    continue;
                var originals = OriginalsOf(defi, key, context);
                foreach (var column in columns)
                {
                    var name = column.DbColumnFullName;
                    if (originals.Any(o => o.ColumnName == name))
                        continue;
                    var cell = old.Entities[0].GetCell(name);
                    if (cell == null)
                        continue;
                    originals.Add(new EntityOrigianlField { ColumnName = name, OriginalValue = cell.OriginalValue });
                }
            }
        }
        return true;
    }

    public void Finish(IQueryParsingContext context)
    {
        foreach (var toDelete in byTableToDelete)
        {
            DatabaseTableSolutionItem? existing = null;
            if (!byTable.TryGetValue(toDelete.Key, out existing))
            {
                var phantom = new DatabaseTableSolutionItem(toDelete.Key, true); // true, because we only have SingleRow here
                existing = (sessionService.CurrentSession?.Find(phantom) as DatabaseTableSolutionItem) ?? phantom;
                context.ProduceItem(existing);
            }
            existing.Entries.RemoveIf(e => toDelete.Value.Contains(e.Key));
            existing.DeletedEntries ??= new();
            existing.DeletedEntries.AddRange(toDelete.Value);
            existing.DeletedEntries = existing.DeletedEntries.Distinct().ToList();
        }
    }
}