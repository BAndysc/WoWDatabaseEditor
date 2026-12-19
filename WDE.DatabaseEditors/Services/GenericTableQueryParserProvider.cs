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
    private Dictionary<(DatabaseTable, DatabaseKey), DatabaseTableSolutionItem> byTableKey = new();
    
    public GenericTableQueryParserProvider(ITableDefinitionProvider tableDefinitionProvider,
        IDatabaseTableDataProvider loader,
        ISessionService sessionService)
    {
        this.tableDefinitionProvider = tableDefinitionProvider;
        this.loader = loader;
        this.sessionService = sessionService;
    }

    private async Task<IList<DatabaseKey>> TryEvaluateKeys(DatabaseTableDefinitionJson definition,
        DatabaseForeignTableJson? foreign, 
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
            var result = await loader.Load(definition.Id, condition.RawSql, 0, 100, null);
            if (result == null)
                return keys;
            if (result.Entities.Count == 100)
            {
                context.AddError($"Finding keys for table {definition.TableName} with condition '" + condition.RawSql + "' returned more than 100 rows, skpping");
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
            return ParseDeleteConditions(deleteQuery, context);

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
                var keys = await TryEvaluateKeys(defi, null, condition, context);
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
                var item = new DatabaseTableSolutionItem(defi.Id, defi.IgnoreEquality);
                item.Entries.Add(new SolutionItemDatabaseEntity(key, false, false));
                context.ProduceItem(item);
            }
        }

        return true;
    }

    private bool ParseDeleteConditions(DeleteQuery deleteConditions, IQueryParsingContext context)
    {
        foreach (var where in deleteConditions.Where.Conditions)
        {
            var sourceTypeColumn = where.Columns.IndexOf("SourceTypeOrReferenceId");
            if (sourceTypeColumn == -1)
                return false;

            if (!(where.Values[sourceTypeColumn] is long sourceType))
                return false;

            var defi = tableDefinitionProvider.Definitions.FirstOrDefault(d =>
                d.IsOnlyConditionsTable == OnlyConditionMode.IgnoreTableCompletely &&
                d.Condition?.SourceType == sourceType);

            if (defi == null || defi.PrimaryKey.Count != 1)
                return false;

            var sourceEntryColumn = where.Columns.IndexOf("SourceEntry");
            var sourceGroupColumn = where.Columns.IndexOf("SourceGroup");
            var sourceIdColumn = where.Columns.IndexOf("SourceId");

            DatabaseKey? key = null;

            if (defi.Condition!.SourceEntryColumn.HasValue && defi.PrimaryKey[0] == defi.Condition!.SourceEntryColumn.Value)
            {
                if (sourceEntryColumn == -1)
                    return false;

                if (where.Values[sourceEntryColumn] is not long sourceEntry)
                    return false;

                key = new DatabaseKey(sourceEntry);
            }
            else if (defi.Condition!.SourceGroupColumn != null && defi.PrimaryKey[0] == defi.Condition!.SourceGroupColumn.Name)
            {
                if (sourceGroupColumn == -1)
                    return false;

                if (where.Values[sourceGroupColumn] is not long sourceGroup)
                    return false;

                key = new DatabaseKey(sourceGroup);
            }
            else if (defi.Condition!.SourceIdColumn.HasValue && defi.PrimaryKey[0] == defi.Condition!.SourceIdColumn.Value)
            {
                if (sourceIdColumn == -1)
                    return false;

                if (where.Values[sourceIdColumn] is not long sourceId)
                    return false;

                key = new DatabaseKey(sourceId);
            }

            if (!key.HasValue)
                return false;

            context.ProduceItem(new DatabaseTableSolutionItem(key.Value, false, true, new DatabaseTable(defi.DataDatabaseType, defi.TableName), false));
        }

        return true;
    }

    public async Task<bool> ParseInsert(InsertQuery query, IQueryParsingContext context)
    {
        if (query.TableName == DatabaseTable.WorldTable("conditions"))
            return ParseInsertConditions(query, context);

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
                var item = new DatabaseTableSolutionItem(defi.Id, defi.IgnoreEquality);
                item.Entries.Add(new SolutionItemDatabaseEntity(new DatabaseKey(lkey), false, false));
                context.ProduceItem(item);
            }
        }

        return true;
    }

    private bool ParseInsertConditions(InsertQuery query, IQueryParsingContext context)
    {
        var sourceTypeColumn = query.Columns.IndexOf("SourceTypeOrReferenceId");
        if (sourceTypeColumn == -1)
            return false;

        var sourceEntryColumn = query.Columns.IndexOf("SourceEntry");
        var sourceGroupColumn = query.Columns.IndexOf("SourceGroup");
        var sourceIdColumn = query.Columns.IndexOf("SourceId");

        if (sourceEntryColumn == -1 && sourceGroupColumn == -1 && sourceIdColumn == -1)
            return false;

        foreach (var insert in query.Inserts)
        {
            if (!(insert[sourceTypeColumn] is long sourceType))
                return false;

            var defi = tableDefinitionProvider.Definitions.FirstOrDefault(d =>
                d.IsOnlyConditionsTable == OnlyConditionMode.IgnoreTableCompletely &&
                d.Condition?.SourceType == sourceType);

            if (defi == null || defi.PrimaryKey.Count != 1)
                return false;

            DatabaseKey? key = null;

            if (defi.Condition!.SourceEntryColumn.HasValue && defi.PrimaryKey[0] == defi.Condition!.SourceEntryColumn.Value)
            {
                if (sourceEntryColumn == -1)
                    return false;

                if (insert[sourceEntryColumn] is not long sourceEntry)
                    return false;

                key = new DatabaseKey(sourceEntry);
            }
            else if (defi.Condition!.SourceGroupColumn != null && defi.PrimaryKey[0] == defi.Condition!.SourceGroupColumn.Name)
            {
                if (sourceGroupColumn == -1)
                    return false;

                if (insert[sourceGroupColumn] is not long sourceGroup)
                    return false;

                key = new DatabaseKey(sourceGroup);
            }
            else if (defi.Condition!.SourceIdColumn.HasValue && defi.PrimaryKey[0] == defi.Condition!.SourceIdColumn.Value)
            {
                if (sourceIdColumn == -1)
                    return false;

                if (insert[sourceIdColumn] is not long sourceId)
                    return false;

                key = new DatabaseKey(sourceId);
            }

            if (!key.HasValue)
                return false;

            context.ProduceItem(new DatabaseTableSolutionItem(key.Value, false, true, new DatabaseTable(defi.DataDatabaseType, defi.TableName), false));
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
            var keys = await TryEvaluateKeys(defi, null, condition, context);
            foreach (var key in keys)
            {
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
            var keys = await TryEvaluateKeys(defi, foreign, condition, context);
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