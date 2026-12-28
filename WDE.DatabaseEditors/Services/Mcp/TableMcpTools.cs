using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Prism.Events;
using WDE.Common;
using WDE.Common.Database;
using WDE.Common.Events;
using WDE.Common.Parameters;
using WDE.Common.Services;
using WDE.Common.Services.Mcp;
using WDE.Common.Solution;
using WDE.Common.Managers;
using WDE.DatabaseEditors.Data.Interfaces;
using WDE.DatabaseEditors.Data.Structs;
using WDE.DatabaseEditors.Extensions;
using WDE.DatabaseEditors.Loaders;
using WDE.DatabaseEditors.Services;
using WDE.DatabaseEditors.Models;
using WDE.DatabaseEditors.QueryGenerators;
using WDE.DatabaseEditors.Solution;
using WDE.DatabaseEditors.ViewModels;
using WDE.Module.Attributes;
using WDE.SqlQueryGenerator;

namespace WDE.DatabaseEditors.Services.Mcp;

/// <summary>Raw WHERE fragments of the table tools. The editor's loader shows a modal "Query error" box for a
/// failing query - through MCP that blocked the editor until someone clicked it away - so a fragment is tested
/// here first and its error returned to the caller. A second statement after ';' is refused.</summary>
internal static class TableWhere
{
    public static async Task Validate(IDatabaseQueryExecutor executor, DatabaseTableDefinitionJson definition, string? where)
    {
        if (string.IsNullOrWhiteSpace(where))
            return;
        if (HasStatementSeparator(where))
            throw new McpToolException("'where' must be a single condition (a ';' outside quotes starts another statement).");
        try
        {
            await executor.ExecuteSelectSql(definition, $"SELECT 1 FROM `{definition.TableName}` WHERE {where} LIMIT 0");
        }
        catch (Exception e)
        {
            throw new McpToolException($"Invalid 'where' for {definition.TableName}: {e.Message}");
        }
    }

    /// <summary>The keys of the rows a WHERE selects, for Template/MultiRecord tables (their loader takes keys,
    /// not a WHERE).</summary>
    public static async Task<DatabaseKey[]> ResolveKeys(IDatabaseQueryExecutor executor, DatabaseTableDefinitionJson definition,
        string? where, long? offset, int limit)
    {
        await Validate(executor, definition, where);
        var keyColumn = definition.GroupByKeys[0].ColumnName;
        var keyQuery = $"SELECT DISTINCT `{keyColumn}` FROM `{definition.TableName}`" +
                       (string.IsNullOrWhiteSpace(where) ? "" : $" WHERE {where}") +
                       $" ORDER BY `{keyColumn}` LIMIT {Math.Max(0, offset ?? 0)}, {Math.Clamp(limit, 1, 300)}";
        IDatabaseSelectResult keyResult;
        try
        {
            keyResult = await executor.ExecuteSelectSql(definition, keyQuery);
        }
        catch (Exception e)
        {
            throw new McpToolException($"Could not find the rows of {definition.TableName}: {e.Message}");
        }

        var found = new List<DatabaseKey>();
        for (int i = 0; i < keyResult.Rows; ++i)
        {
            if (keyResult.Value(i, 0) is { } keyValue)
                found.Add(new DatabaseKey(Convert.ToInt64(keyValue)));
        }
        return found.ToArray();
    }

    private static bool HasStatementSeparator(string sql)
    {
        char? quote = null;
        for (int i = 0; i < sql.Length; ++i)
        {
            char c = sql[i];
            if (quote != null)
            {
                if (c == '\\' && quote != '`') { i++; continue; }
                if (c == quote) quote = null;
                continue;
            }
            if (c is '\'' or '"' or '`') { quote = c; continue; }
            if (c == ';') return true;
        }
        return false;
    }
}

internal static class TableKey
{
    // The loader builds its WHERE from every key column, a shorter key crashed it ("Nullable object must have a
    // value"). A full key is a key; on a flat table a shorter one means the rows starting with it (all equipment
    // sets of one creature) and is returned as a WHERE.
    public static (DatabaseKey[]? keys, string? where) FromInput(DatabaseTableDefinitionJson definition, IReadOnlyList<long> key)
    {
        var columns = definition.GroupByKeys;
        if (key.Count == columns.Count)
            return (new[] { new DatabaseKey(key) }, null);
        if (key.Count < columns.Count && definition.RecordMode == RecordMode.SingleRow)
            return (null, string.Join(" AND ", columns.Take(key.Count)
                .Select((c, i) => $"`{definition.TableName}`.`{c}` = {key[i].ToString(System.Globalization.CultureInfo.InvariantCulture)}")));
        throw new McpToolException($"The key of {definition.TableName} is ({string.Join(", ", columns)}); got {key.Count} value(s).");
    }
}

internal static class TableLoad
{
    // MCP must never wait on the loader's error dialog: errors come back to the caller
    public static async Task<IDatabaseTableData?> LoadSilently(IDatabaseTableDataProvider provider, DatabaseTable table,
        string? where, long? offset, int? limit, DatabaseKey[]? keys)
    {
        try
        {
            return await provider.Load(table, where, offset, limit, keys, silent: true);
        }
        catch (TableLoadException e)
        {
            throw new McpToolException(e.Message);
        }
    }

    // Rows that will be written back: the editors keep only the user part of auto-commented columns (the generator
    // prefixes "<generated> // " again on save). Without this, every table_change on a group re-prefixed the
    // comments of the rows it kept ("Helix // Helix // text").
    public static async Task<IDatabaseTableData?> LoadForEdit(IDatabaseTableDataProvider provider, ICommentGeneratorService commentGenerator,
        DatabaseTable table, string? where, long? offset, int? limit, DatabaseKey[]? keys)
    {
        var data = await LoadSilently(provider, table, where, offset, limit, keys);
        if (data == null)
            return null;
        data.StripAutoComments(commentGenerator);
        return data;
    }
}

internal static class TableResolver
{
    // spell_condition, quest_condition...: editors of `conditions` rows of one source type, the table doesn't exist
    // ("Table 'world.spell_condition' doesn't exist" from table_select)
    public static string? ConditionsOnlyHint(DatabaseTableDefinitionJson definition)
    {
        if (definition.IsOnlyConditionsTable != OnlyConditionMode.IgnoreTableCompletely || definition.Condition == null)
            return null;
        var condition = definition.Condition;
        var key = new List<string>();
        if (condition.SourceGroupColumn != null)
            key.Add($"SourceGroup = {condition.SourceGroupColumn.Name.ColumnName}");
        if (condition.SourceEntryColumn != null)
            key.Add($"SourceEntry = {condition.SourceEntryColumn.Value.ColumnName}");
        if (condition.SourceIdColumn != null)
            key.Add($"SourceId = {condition.SourceIdColumn.Value.ColumnName}");
        return $"{definition.TableName} is not a database table: it edits the `conditions` rows with SourceTypeOrReferenceId = {condition.SourceType}" +
               (key.Count > 0 ? $" ({string.Join(", ", key)})" : "") + ". Use the trinity_condition_* tools.";
    }

    public static void ThrowIfConditionsOnly(DatabaseTableDefinitionJson definition)
    {
        if (ConditionsOnlyHint(definition) is { } hint)
            throw new McpToolException(hint);
    }

    public static DatabaseTableDefinitionJson Resolve(ITableDefinitionProvider definitionProvider, string table)
    {
        if (DatabaseTable.TryParse(table, out var parsed))
        {
            var definition = definitionProvider.GetDefinitionByTableName(parsed);
            if (definition != null)
                return definition;
        }

        // bare table name may live in the hotfix database or be a foreign (sub)table
        var hotfix = definitionProvider.GetDefinitionByTableName(DatabaseTable.HotfixTable(table));
        if (hotfix != null)
            return hotfix;

        var foreign = definitionProvider.GetDefinitionByForeignTableName(DatabaseTable.Parse(table))
                      ?? definitionProvider.GetDefinitionByForeignTableName(DatabaseTable.HotfixTable(table));
        if (foreign != null)
            return foreign;

        throw new McpToolException($"No editor definition for table '{table}' (see table_list).{OtherToolHint(table)}");
    }

    // tables that have their own editor (and MCP tools) instead of a generic table definition - an agent asking
    // table_select for loot got only "no editor definition"
    private static string OtherToolHint(string table)
    {
        var name = table.ToLowerInvariant();
        if (name.EndsWith("_loot_template"))
            return " Loot tables have their own editor; read the rows with sql_select.";
        if (name is "smart_scripts")
            return " Use smart_script_get / smart_script_update.";
        if (name is "conditions")
            return " Use trinity_condition_get / trinity_condition_update.";
        if (name is "creature_ai_scripts")
            return " Use the eventai_* tools.";
        if (name.StartsWith("dbscripts_on_"))
            return " Use the dbscript_* tools.";
        return " Raw tables can be read with sql_select (sql_list_raw_tables lists them).";
    }
}

public sealed class TableListInput
{
    [Description("Optional case-insensitive substring filter over table names and friendly names")]
    public string? Filter { get; init; }
}

public sealed class TableInfo
{
    public required string Table { get; init; }
    public required string FriendlyName { get; init; }
    public required string Database { get; init; }
    public required string RecordMode { get; init; }
    public string? Group { get; init; }
    public string? Description { get; init; }
    public required List<string> PrimaryKey { get; init; }
    [Description("Set when this is not a database table but an editor for `conditions` rows: what to use instead")]
    public string? ConditionsOnly { get; init; }
}

[AutoRegister]
[SingleInstance]
public class TableListTool : McpTool<TableListInput, List<TableInfo>>
{
    private readonly ITableDefinitionProvider definitionProvider;

    public TableListTool(ITableDefinitionProvider definitionProvider)
    {
        this.definitionProvider = definitionProvider;
    }

    public override string Name => "table_list";
    public override string Description => "Lists database tables known to the editor with their friendly names and editing mode (SingleRow = flat rows, MultiRecord = grouped by key, Template = one entity per key). These are the tables the generic table editor (and the table_* tools) can work with.";

    protected override Task<List<TableInfo>> Execute(TableListInput input, CancellationToken token)
    {
        var result = definitionProvider.Definitions
            .Where(d => string.IsNullOrEmpty(input.Filter) ||
                        d.TableName.Contains(input.Filter, StringComparison.OrdinalIgnoreCase) ||
                        d.Name.Contains(input.Filter, StringComparison.OrdinalIgnoreCase))
            .Select(d => new TableInfo
            {
                Table = d.TableName,
                FriendlyName = d.Name,
                Database = d.DataDatabaseType.ToString(),
                RecordMode = d.RecordMode.ToString(),
                Group = d.GroupName,
                Description = string.IsNullOrEmpty(d.Description) ? null : d.Description,
                PrimaryKey = d.PrimaryKey?.Select(k => k.ToString()).ToList() ?? new List<string>(),
                ConditionsOnly = TableResolver.ConditionsOnlyHint(d)
            })
            .OrderBy(t => t.Table)
            .ToList();
        return Task.FromResult(result);
    }
}

public sealed class TableDescribeInput
{
    [Description("Table name, i.e. 'creature_template' (optionally 'hotfix.some_table')")]
    public required string Table { get; init; }
}

public sealed class ColumnDescription
{
    [Description("Full database column name; foreign-table columns are prefixed with 'table.'")]
    public required string Column { get; init; }
    public required string FriendlyName { get; init; }
    public string? Help { get; init; }
    [Description("Value type: long/uint/int/float/string or a parameter key usable with parameter_search")]
    public required string ValueType { get; init; }
    public bool CanBeNull { get; init; }
    public bool ReadOnly { get; init; }
    public bool AutoIncrement { get; init; }
    public object? Default { get; init; }
}

public sealed class TableDescription
{
    public required TableInfo Table { get; init; }
    public required List<ColumnDescription> Columns { get; init; }
}

[AutoRegister]
[SingleInstance]
public class TableDescribeTool : McpTool<TableDescribeInput, TableDescription>
{
    private readonly ITableDefinitionProvider definitionProvider;

    public TableDescribeTool(ITableDefinitionProvider definitionProvider)
    {
        this.definitionProvider = definitionProvider;
    }

    public override string Name => "table_describe";
    public override string Description => "Describes a table the way the editor sees it: friendly column names, help texts and parameter value types (i.e. a column holding spell ids reports SpellParameter, searchable via parameter_search).";

    protected override Task<TableDescription> Execute(TableDescribeInput input, CancellationToken token)
    {
        var definition = TableResolver.Resolve(definitionProvider, input.Table);
        var columns = definition.TableColumns.Values
            .Where(c => c.IsActualDatabaseColumn)
            .Select(c => new ColumnDescription
            {
                Column = c.DbColumnFullName.ToString(),
                FriendlyName = c.Name,
                Help = c.Help,
                ValueType = c.ValueType,
                CanBeNull = c.CanBeNull,
                ReadOnly = c.IsReadOnly,
                AutoIncrement = c.AutoIncrement,
                Default = c.Default is null or bool or string ? c.Default : c.Default.ToString()
            })
            .ToList();

        return Task.FromResult(new TableDescription
        {
            Table = new TableInfo
            {
                Table = definition.TableName,
                FriendlyName = definition.Name,
                Database = definition.DataDatabaseType.ToString(),
                RecordMode = definition.RecordMode.ToString(),
                Group = definition.GroupName,
                Description = string.IsNullOrEmpty(definition.Description) ? null : definition.Description,
                PrimaryKey = definition.PrimaryKey?.Select(k => k.ToString()).ToList() ?? new List<string>()
            },
            Columns = columns
        });
    }
}

public sealed class TableSelectInput
{
    [Description("Table name, i.e. 'creature_template'")]
    public required string Table { get; init; }

    [Description("Optional raw SQL WHERE condition, i.e. 'entry BETWEEN 100 AND 200'")]
    public string? Where { get; init; }

    [Description("Primary key value(s) of the rows to load (alternative to where)")]
    public List<long>? Key { get; init; }

    [Description("Maximum number of rows (default 50)")]
    public int Limit { get; init; } = 50;

    [Description("Row offset for paging")]
    public long? Offset { get; init; }

    [Description("Optional: only these columns (names as in table_describe, i.e. ['entry', 'name', 'faction']). A full creature_template row has ~80 columns - ask only for what you need to keep the answer small.")]
    public List<string>? Columns { get; init; }
}

public sealed class TableSelectOutput
{
    public required int RowCount { get; init; }
    [Description("Rows as column -> value maps")]
    public required List<Dictionary<string, object?>> Rows { get; init; }
    [Description("Per row: parameter columns resolved to readable names (only when known)")]
    public required List<Dictionary<string, string>> ReadableValues { get; init; }
}

[AutoRegister]
[SingleInstance]
public class TableSelectTool : McpTool<TableSelectInput, TableSelectOutput>
{
    private readonly ITableDefinitionProvider definitionProvider;
    private readonly IDatabaseTableDataProvider tableDataProvider;
    private readonly IParameterFactory parameterFactory;
    private readonly IDatabaseQueryExecutor queryExecutor;

    public TableSelectTool(ITableDefinitionProvider definitionProvider,
        IDatabaseTableDataProvider tableDataProvider,
        IParameterFactory parameterFactory,
        IDatabaseQueryExecutor queryExecutor)
    {
        this.definitionProvider = definitionProvider;
        this.tableDataProvider = tableDataProvider;
        this.parameterFactory = parameterFactory;
        this.queryExecutor = queryExecutor;
    }

    public override string Name => "table_select";
    public override string Description => "Loads rows of a table through the editor's data model: returns raw values plus readable names for parameter columns (spells, factions, flags...). Use table_describe first to see the columns.";

    protected override async Task<TableSelectOutput> Execute(TableSelectInput input, CancellationToken token)
    {
        var definition = TableResolver.Resolve(definitionProvider, input.Table);
        TableResolver.ThrowIfConditionsOnly(definition);
        DatabaseKey[]? keys = null;
        var where = input.Where;
        if (input.Key is { Count: > 0 })
        {
            if (where != null)
                throw new McpToolException("Pass key or where, not both");
            (keys, where) = TableKey.FromInput(definition, input.Key);
        }
        long? offset = input.Offset;

        // Template and MultiRecord tables are loaded per key (one entity / one group), the loader takes neither a
        // WHERE nor "the first N rows" for them - without a key it used to fail with a null reference. Find the
        // keys the request is about first.
        if (definition.RecordMode != RecordMode.SingleRow && keys == null)
        {
            var found = await TableWhere.ResolveKeys(queryExecutor, definition, where, offset, input.Limit);
            if (found.Length == 0)
                return new TableSelectOutput { RowCount = 0, Rows = new(), ReadableValues = new() };
            keys = found;
            where = null;
            offset = null;
        }
        else
            await TableWhere.Validate(queryExecutor, definition, where);

        var data = await TableLoad.LoadSilently(tableDataProvider, definition.Id, where, offset, Math.Max(1, input.Limit), keys);
        if (data == null)
            throw new McpToolException("Could not load table data (is the database connected?)");

        HashSet<string>? wantedColumns = null;
        if (input.Columns is { Count: > 0 })
        {
            var known = definition.TableColumns.Keys.Select(c => c.ToString()).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var unknown = input.Columns.Where(c => !known.Contains(c)).ToList();
            if (unknown.Count > 0)
                throw new McpToolException($"Unknown column(s) of {definition.TableName}: {string.Join(", ", unknown)} (see table_describe)");
            wantedColumns = input.Columns.ToHashSet(StringComparer.OrdinalIgnoreCase);
        }

        var rows = new List<Dictionary<string, object?>>();
        var readable = new List<Dictionary<string, string>>();
        foreach (var entity in data.Entities)
        {
            token.ThrowIfCancellationRequested();
            var row = new Dictionary<string, object?>();
            var names = new Dictionary<string, string>();
            foreach (var field in entity.Fields)
            {
                var columnName = field.FieldName.ToString();
                if (wantedColumns != null && !wantedColumns.Contains(columnName))
                    continue;
                var value = field.Object;
                row[columnName] = value is null or bool or string || value is sbyte or byte or short or ushort or int or uint or long or ulong or float or double or decimal
                    ? value
                    : value.ToString();

                if (value != null &&
                    definition.TableColumns.TryGetValue(field.FieldName, out var columnDefinition) &&
                    columnDefinition.ValueType.EndsWith("Parameter", StringComparison.Ordinal) &&
                    !columnDefinition.IsTypeString &&
                    parameterFactory.IsRegisteredLong(columnDefinition.ValueType))
                {
                    try
                    {
                        var longValue = Convert.ToInt64(value);
                        var parameter = parameterFactory.Factory(columnDefinition.ValueType);
                        // a parameter that resolves its name from the database only has a "123 (fetching)" placeholder synchronously
                        // and what some columns mean depends on another column of the row, i.e. the object of a quest objective
                        var asString = parameter switch
                        {
                            IAsyncContextualParameter<long, DatabaseEntity> asyncContextual => await asyncContextual.ToStringAsync(longValue, token, entity),
                            IContextualParameter<long, DatabaseEntity> contextual => contextual.ToString(longValue, entity),
                            IAsyncParameter<long> asyncParameter => await asyncParameter.ToStringAsync(longValue, token),
                            _ => parameter.ToString(longValue)
                        };
                        if (asString != longValue.ToString())
                            names[columnName] = asString;
                    }
                    catch (Exception)
                    {
                        // unresolvable value - raw value is still in the row
                    }
                }
            }
            rows.Add(row);
            readable.Add(names);
        }

        return new TableSelectOutput
        {
            RowCount = rows.Count,
            Rows = rows,
            ReadableValues = readable
        };
    }
}

public enum TableOperation
{
    Insert,
    Update,
    Delete
}

public sealed class TableChangeInput
{
    [Description("Table name, i.e. 'creature_template'")]
    public required string Table { get; init; }

    [Description("What to do with the row(s)")]
    public required TableOperation Operation { get; init; }

    [Description("Primary key value(s) of the affected row(s); optional for insert when the key columns are part of fields")]
    public List<long>? Key { get; init; }

    [Description("For update: optional raw SQL WHERE selecting the rows to update instead of key (useful for MultiRecord tables)")]
    public string? Where { get; init; }

    [Description("Column -> value map (full column names as in table_describe)")]
    public Dictionary<string, JsonElement>? Fields { get; init; }

    [Description("For insert: several new rows at once, each like fields (with the key columns); use it instead of fields. All or none are inserted")]
    public List<Dictionary<string, JsonElement>>? Rows { get; init; }

    [Description("When true, the generated SQL is also executed against the database. Default: false = only return the SQL for review")]
    public bool Execute { get; init; }

    [Description("True = only the SQL, also when the table is open in the editor: the document stays as it is. Has no effect with execute")]
    public bool OnlySql { get; init; }
}

public sealed class TableChangeOutput
{
    public required string Sql { get; init; }
    public required bool Executed { get; init; }
    [Description("True when the change was applied to an open table editor document instead (visible, undoable; save it with document_save)")]
    public required bool AppliedToOpenDocument { get; init; }
    public string? Warning { get; init; }
}

[AutoRegister]
[SingleInstance]
public class TableChangeTool : McpTool<TableChangeInput, TableChangeOutput>
{
    private readonly ITableDefinitionProvider definitionProvider;
    private readonly IDatabaseTableDataProvider tableDataProvider;
    private readonly IDatabaseTableModelGenerator modelGenerator;
    private readonly IQueryGenerator queryGenerator;
    private readonly IDatabaseQueryExecutor queryExecutor;
    private readonly IDocumentManager documentManager;
    private readonly System.Lazy<WDE.Common.Services.Mcp.IMcpWriteRecorder> writeRecorder;
    private readonly ICommentGeneratorService commentGenerator;

    public TableChangeTool(ITableDefinitionProvider definitionProvider,
        IDatabaseTableDataProvider tableDataProvider,
        IDatabaseTableModelGenerator modelGenerator,
        IQueryGenerator queryGenerator,
        IDatabaseQueryExecutor queryExecutor,
        IDocumentManager documentManager,
        System.Lazy<WDE.Common.Services.Mcp.IMcpWriteRecorder> writeRecorder,
        ICommentGeneratorService commentGenerator)
    {
        this.commentGenerator = commentGenerator;
        this.writeRecorder = writeRecorder;
        this.definitionProvider = definitionProvider;
        this.tableDataProvider = tableDataProvider;
        this.modelGenerator = modelGenerator;
        this.queryGenerator = queryGenerator;
        this.queryExecutor = queryExecutor;
        this.documentManager = documentManager;
    }

    public override string Name => "table_change";
    public override string Description => "Inserts, updates or deletes rows of a table through the editor's model and query generator (same SQL as the editor's Save). Updates by key are applied to an OPEN table editor document when one shows the row (visible + undoable; user saves via document_save). Otherwise, by default only returns the SQL for review; pass execute=true to apply it. Insert refuses a key that already exists (use Update). On multi-record tables (several rows per key, e.g. creature_questender) Update/Delete affect only the rows selected by the full primary key or by 'where'; a group key alone is refused when the group has more than one row.";
    public override bool Mutating => true;

    protected override async Task<TableChangeOutput> Execute(TableChangeInput input, CancellationToken token)
    {
        var definition = TableResolver.Resolve(definitionProvider, input.Table);
        TableResolver.ThrowIfConditionsOnly(definition);
        if (input.Rows is { Count: > 0 } newRows)
        {
            if (input.Operation != TableOperation.Insert || ForeignTableNamed(definition, input.Table) != null)
                throw new McpToolException("rows is only for Insert into the main table of a definition; use fields");
            if (input.Fields is { Count: > 0 } || input.Key is { Count: > 0 } && newRows.Count > 1)
                throw new McpToolException("Give either fields or rows; the rows have their key columns in them");
        }

        // creature_template_addon is a foreign table of creature_template: the name resolves to the main definition,
        // and a Delete by key deleted the creature_template row. The change applies to the foreign table only.
        if (ForeignTableNamed(definition, input.Table) is { } foreign)
        {
            if (input.Operation == TableOperation.Delete)
                return await DeleteForeignRow(definition, foreign, input);
            // the foreign row is part of the main row: insert/update are an update of the main row's foreign columns
            // (the generator inserts the foreign row when it is missing)
            input = new TableChangeInput
            {
                Table = definition.TableName,
                Operation = TableOperation.Update,
                Key = input.Key,
                Where = input.Where,
                Fields = input.Fields?.ToDictionary(
                    f => f.Key.Contains('.') ? f.Key : $"{foreign.TableName}.{f.Key}",
                    f => f.Value),
                Execute = input.Execute,
                OnlySql = input.OnlySql
            };
        }

        var openDocuments = FindOpenDocuments(definition);
        if (input.Operation == TableOperation.Update && openDocuments.Count > 0 && input is not { OnlySql: true, Execute: false } &&
            input.Key is { Count: > 0 } && input.Fields is { Count: > 0 } && input.Where == null)
        {
            // every open document of the table, not only the first one: with two creature_template tabs open, a
            // change of the second creature only returned SQL with a "not reflected" warning
            foreach (var openDocument in openDocuments)
            {
                var applied = TryApplyToOpenDocument(definition, openDocument, input);
                if (applied != null)
                    return applied;
            }
        }

        IQuery query = input.Operation switch
        {
            TableOperation.Insert => await GenerateInsert(definition, input),
            TableOperation.Update => await GenerateUpdate(definition, input),
            TableOperation.Delete => await GenerateDelete(definition, input),
            _ => throw new McpToolException($"Unknown operation {input.Operation}")
        };

        IReadOnlyList<string> sessionWarnings = Array.Empty<string>();
        if (input.Execute)
        {
            // the change lands in the active editor session as table editor items, like a save from the editor
            sessionWarnings = await writeRecorder.Value.ExecuteAndRecord(
                $"{definition.TableName}: {input.Operation.ToString().ToLowerInvariant()} {DescribeRows(definition, input)}",
                query, () => queryExecutor.ExecuteSql(definition, query));
        }

        return new TableChangeOutput
        {
            Sql = query.QueryString,
            Executed = input.Execute,
            AppliedToOpenDocument = false,
            Warning = string.Join(" ", new[]
            {
                openDocuments.Count > 0 ? "A document for this table is open in the editor; it will not reflect this change until reloaded." : null
            }.Concat(sessionWarnings).Where(w => w != null)) is { Length: > 0 } warning ? warning : null
        };
    }

    private static DatabaseForeignTableJson? ForeignTableNamed(DatabaseTableDefinitionJson definition, string table)
    {
        var name = table.Contains('.') ? table[(table.LastIndexOf('.') + 1)..] : table;
        name = name.Trim('`');
        if (string.Equals(name, definition.TableName, StringComparison.OrdinalIgnoreCase))
            return null;
        return definition.ForeignTable?.FirstOrDefault(f => string.Equals(f.TableName, name, StringComparison.OrdinalIgnoreCase)) is { TableName: not null } found
            ? found
            : null;
    }

    private async Task<TableChangeOutput> DeleteForeignRow(DatabaseTableDefinitionJson definition, DatabaseForeignTableJson foreign, TableChangeInput input)
    {
        if (input.Where != null || input.Fields is { Count: > 0 })
            throw new McpToolException($"Delete of a {foreign.TableName} row takes only key ({string.Join(", ", foreign.ForeignKeys.Select(k => k.ColumnName))})");
        if (input.Key == null || input.Key.Count != foreign.ForeignKeys.Length)
            throw new McpToolException($"Delete of a {foreign.TableName} row requires key: {string.Join(", ", foreign.ForeignKeys.Select(k => k.ColumnName))}");
        var where = string.Join(" AND ", foreign.ForeignKeys.Select((k, i) => $"`{k.ColumnName}` = {input.Key[i]}"));
        var count = await queryExecutor.ExecuteSelectSql(definition, $"SELECT COUNT(*) FROM `{foreign.TableName}` WHERE {where}");
        if (count.Rows == 0 || Convert.ToInt64(count.Value(0, 0)) == 0)
            throw new McpToolException($"No {foreign.TableName} row matches the key");
        var query = Queries.Raw(definition.DataDatabaseType, $"DELETE FROM `{foreign.TableName}` WHERE {where};");
        IReadOnlyList<string> sessionWarnings = Array.Empty<string>();
        if (input.Execute)
            sessionWarnings = await writeRecorder.Value.ExecuteAndRecord($"{foreign.TableName}: delete {string.Join("/", input.Key)}",
                query, () => queryExecutor.ExecuteSql(definition, query));
        return new TableChangeOutput
        {
            Sql = query.QueryString,
            Executed = input.Execute,
            AppliedToOpenDocument = false,
            Warning = sessionWarnings.Count > 0 ? string.Join(" ", sessionWarnings) : null
        };
    }

    // "42655/0/0" for the session item's title: the key, else the primary key columns given in fields, else the where
    private static string DescribeRows(DatabaseTableDefinitionJson definition, TableChangeInput input)
    {
        if (input.Key is { Count: > 0 } key)
            return string.Join("/", key);
        if ((input.Fields ?? input.Rows?.FirstOrDefault()) is { Count: > 0 } fields)
        {
            var values = definition.PrimaryKey
                .Select(column => fields.TryGetValue(column.ColumnName, out var value) ? value.ToString() : null)
                .TakeWhile(value => value != null)
                .ToList();
            if (values.Count > 0)
                return string.Join("/", values) + (input.Rows is { Count: > 1 } rows ? $" and {rows.Count - 1} more" : "");
        }
        return input.Where ?? "";
    }

    private List<ViewModelBase> FindOpenDocuments(DatabaseTableDefinitionJson definition)
    {
        var result = new List<ViewModelBase>();
        foreach (var document in documentManager.OpenedDocuments)
        {
            if (document is ViewModelBase vm &&
                vm.SolutionItem is DatabaseTableSolutionItem item &&
                item.TableName == definition.Id)
                result.Add(vm);
        }
        return result;
    }

    // Applies field updates to the row(s) shown in the open editor document, like a user edit:
    // visible immediately, undoable, saved via the document's Save. Returns null when the row
    // isn't loaded in that document (caller falls back to the headless SQL path).
    private TableChangeOutput? TryApplyToOpenDocument(DatabaseTableDefinitionJson definition, ViewModelBase vm, TableChangeInput input)
    {
        var key = new DatabaseKey(input.Key!);
        List<DatabaseEntity> matched;
        if (definition.RecordMode == RecordMode.MultiRecord)
        {
            // the entity key is the group key: matching on it alone changed every row of the group
            var primaryKey = definition.PrimaryKey.Where(c => c.ForeignTable == null).ToList();
            var groupKey = definition.GroupByKeys.ToList();
            if (input.Key!.Count == primaryKey.Count && primaryKey.Count > groupKey.Count)
            {
                var wanted = string.Join("\u001f", input.Key.Select(k => k.ToString(System.Globalization.CultureInfo.InvariantCulture)));
                matched = vm.Entities.Where(e => string.Join("\u001f", PrimaryKeyValues(definition, e)) == wanted).ToList();
            }
            else
            {
                matched = vm.Entities.Where(e => e.Key == key).ToList();
                if (matched.Count > 1)
                    throw new McpToolException($"The key selects all {matched.Count} rows of this {definition.TableName} group in the open editor; pass the full primary key " +
                                               $"({string.Join(", ", primaryKey.Select(c => c.ColumnName))}) to pick one row.");
            }
        }
        else
            matched = vm.Entities.Where(e => e.Key == key).ToList();
        if (matched.Count == 0)
            return null;

        if (input.Execute)
            throw new McpToolException("This table's document is open in the editor and shows the row - nothing was changed. Call again with execute=false to edit the open document, then save it with document_save.");

        // one undo step for the whole change (it was one step per field: an undo reverted only the last column)
        using (vm.BulkEdit("Change from an assistant (MCP)"))
        {
            foreach (var entity in matched)
                ApplyFields(definition, entity, input.Fields!);
        }

        IQuery sql;
        if (definition.RecordMode == RecordMode.MultiRecord)
        {
            // the group is written as a whole: the SQL must contain all its rows, not only the changed one
            var groupKeys = matched.Select(e => e.Key).Distinct().ToArray();
            var groupRows = vm.Entities.Where(e => groupKeys.Contains(e.Key)).ToList();
            sql = queryGenerator.GenerateQuery(groupKeys, null, new DatabaseTableData(definition, groupRows));
        }
        else
            sql = queryGenerator.GenerateQuery(new[] { key }, null, new DatabaseTableData(definition, matched));
        return new TableChangeOutput
        {
            Sql = sql.QueryString,
            Executed = false,
            AppliedToOpenDocument = true,
            Warning = null
        };
    }

    private async Task<IQuery> GenerateInsert(DatabaseTableDefinitionJson definition, TableChangeInput input)
    {
        var newRows = input.Rows is { Count: > 0 } several ? several : input.Fields is { Count: > 0 } one ? new() { one } : throw new McpToolException("Insert requires fields or rows");
        var added = new List<(DatabaseKey key, DatabaseEntity entity)>();
        foreach (var fields in newRows)
        {
            var newKey = ResolveKey(definition, input, fields);
            var newEntity = modelGenerator.CreateEmptyEntity(definition, newKey, false);
            ApplyFields(definition, newEntity, fields);
            added.Add((newKey, newEntity));
        }
        if (newRows.Count > 1 && added.Select(a => string.Join("\u001f", PrimaryKeyValues(definition, a.entity))).Distinct().Count() < added.Count)
            throw new McpToolException("Two of the rows have the same primary key");
        var keys = added.Select(a => a.key).Distinct().ToArray();

        // The insert SQL replaces (DELETE + INSERT): an "insert" of an existing creature_template entry wiped the
        // whole row (and its addon/movement rows), one row of a multi-record group deleted the group's other rows.
        if (definition.RecordMode == RecordMode.MultiRecord)
        {
            // keep the rows of the groups: the new ones are added to them
            var existing = await TableLoad.LoadForEdit(tableDataProvider, commentGenerator, definition.Id, null, null, null, keys);
            var rows = existing?.Entities.ToList() ?? new List<DatabaseEntity>();
            var known = rows.Select(r => string.Join("\u001f", PrimaryKeyValues(definition, r))).ToHashSet();
            foreach (var (_, entity) in added)
            {
                var rowKey = PrimaryKeyValues(definition, entity);
                if (known.Contains(string.Join("\u001f", rowKey)))
                    throw new McpToolException($"A row with the primary key {string.Join("/", rowKey)} already exists in {definition.TableName}; use operation Update to change it.");
                rows.Add(entity);
            }
            return queryGenerator.GenerateQuery(keys, null, new DatabaseTableData(definition, rows));
        }

        foreach (var (_, entity) in added)
            if (await RowExists(definition, entity))
                throw new McpToolException($"{definition.TableName} already has a row with the key {string.Join("/", PrimaryKeyValues(definition, entity))}; use operation Update to change it (Insert would replace the whole row).");
        return queryGenerator.GenerateInsertQuery(keys, new DatabaseTableData(definition, added.Select(a => a.entity).ToList()));
    }

    private static List<string> PrimaryKeyValues(DatabaseTableDefinitionJson definition, DatabaseEntity entity) =>
        definition.PrimaryKey.Where(column => column.ForeignTable == null).Select(column => entity.GetCell(column) switch
        {
            DatabaseField<long> l => Convert.ToString(l.Current.Value, System.Globalization.CultureInfo.InvariantCulture) ?? "",
            DatabaseField<string> t => t.Current.Value ?? "",
            DatabaseField<float> f => Convert.ToString(f.Current.Value, System.Globalization.CultureInfo.InvariantCulture) ?? "",
            _ => ""
        }).ToList();

    private async Task<bool> RowExists(DatabaseTableDefinitionJson definition, DatabaseEntity entity)
    {
        var conditions = new List<string>();
        foreach (var column in definition.PrimaryKey)
        {
            if (column.ForeignTable != null)
                continue;
            var cell = entity.GetCell(column);
            object? value = cell switch
            {
                DatabaseField<long> l => l.Current.Value,
                DatabaseField<string> s => s.Current.Value,
                DatabaseField<float> f => f.Current.Value,
                _ => null
            };
            if (value == null)
                return false; // incomplete key (e.g. auto increment) - nothing to compare against
            conditions.Add(value is string text
                ? $"`{column.ColumnName}` = '{text.Replace("\\", "\\\\").Replace("'", "\\'")}'"
                : $"`{column.ColumnName}` = {Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture)}");
        }
        if (conditions.Count == 0)
            return false;
        var result = await queryExecutor.ExecuteSelectSql(definition,
            $"SELECT 1 FROM `{definition.TableName}` WHERE {string.Join(" AND ", conditions)} LIMIT 1");
        return result.Rows > 0;
    }

    private async Task<IQuery> GenerateUpdate(DatabaseTableDefinitionJson definition, TableChangeInput input)
    {
        if (input.Fields == null || input.Fields.Count == 0)
            throw new McpToolException("Update requires fields");

        if (definition.RecordMode == RecordMode.MultiRecord)
            return await GenerateMultiRecordUpdate(definition, input);

        DatabaseKey[]? keys = null;
        var where = input.Where;
        if (where == null)
        {
            if (input.Key is not { Count: > 0 })
                throw new McpToolException("Update requires key or where");
            (keys, where) = TableKey.FromInput(definition, input.Key);
            if (where != null)
            {
                // a partial key updates every row starting with it - only when it is one
                var count = await queryExecutor.ExecuteSelectSql(definition, $"SELECT COUNT(*) FROM `{definition.TableName}` WHERE {where}");
                var rows = count.Rows > 0 ? Convert.ToInt64(count.Value(0, 0)) : 0;
                if (rows > 1)
                    throw new McpToolException($"The key matches {rows} rows of {definition.TableName}; pass the full primary key " +
                                               $"({string.Join(", ", definition.PrimaryKey.Select(c => c.ColumnName))}).");
            }
        }
        else if (definition.RecordMode != RecordMode.SingleRow)
        {
            // the loader takes keys for these tables - a WHERE crashed with a null reference
            keys = await TableWhere.ResolveKeys(queryExecutor, definition, where, null, 300);
            if (keys.Length == 0)
                throw new McpToolException("No rows matched the given where");
            where = null;
        }
        else
            await TableWhere.Validate(queryExecutor, definition, where);

        var data = await TableLoad.LoadForEdit(tableDataProvider, commentGenerator, definition.Id, where, null, null, keys);
        if (data == null || data.Entities.Count == 0)
            throw new McpToolException("No rows matched the given key/where");
        // the loader makes a new row for a key which doesn't exist
        if (data.Entities.FirstOrDefault(e => !e.ExistInDatabase) is { } missing)
            throw new McpToolException($"{definition.TableName} has no row {missing.GenerateKey(definition)}: use Insert to add it");

        foreach (var entity in data.Entities)
            ApplyFields(definition, entity, input.Fields);

        var affectedKeys = data.Entities.Select(e => e.GenerateKey(definition)).Distinct().ToList();
        return queryGenerator.GenerateQuery(affectedKeys, null, data);
    }

    // A multi-record table is saved per group (DELETE the group + INSERT its rows). The change must reach only the
    // selected rows: applied to the whole group, "quest = 5" on creature_questender 197 turned its four quests into
    // one (the others were deleted as duplicates).
    private async Task<IQuery> GenerateMultiRecordUpdate(DatabaseTableDefinitionJson definition, TableChangeInput input)
    {
        var (groups, selectedRows) = await SelectMultiRecordRows(definition, input, "Update");
        var data = await TableLoad.LoadForEdit(tableDataProvider, commentGenerator, definition.Id, null, null, null, groups.ToArray());
        if (data == null || data.Entities.Count == 0)
            throw new McpToolException("No rows matched the given key/where");

        int changed = 0;
        foreach (var entity in data.Entities)
        {
            if (!selectedRows.Contains(string.Join("\u001f", PrimaryKeyValues(definition, entity))))
                continue;
            ApplyFields(definition, entity, input.Fields!);
            changed++;
        }
        if (changed == 0)
            throw new McpToolException("No rows matched the given key/where");

        return queryGenerator.GenerateQuery(groups, null, data);
    }

    /// <summary>The groups and the rows (primary key tuples) a key or where selects in a multi-record table. A group
    /// key alone is accepted only for a group of one row: everything else is ambiguous.</summary>
    private async Task<(List<DatabaseKey> groups, HashSet<string> selectedRows)> SelectMultiRecordRows(
        DatabaseTableDefinitionJson definition, TableChangeInput input, string operation)
    {
        var primaryKey = definition.PrimaryKey.Where(c => c.ForeignTable == null).ToList();
        var groupKey = definition.GroupByKeys.ToList();
        HashSet<string> selectedRows;
        List<DatabaseKey> groups;

        if (input.Where != null)
        {
            await TableWhere.Validate(queryExecutor, definition, input.Where);
            var columns = string.Join(", ", primaryKey.Select(c => $"`{c.ColumnName}`"));
            var result = await queryExecutor.ExecuteSelectSql(definition,
                $"SELECT {columns} FROM `{definition.TableName}` WHERE {input.Where} LIMIT 1000");
            selectedRows = new();
            var groupSet = new List<DatabaseKey>();
            for (int row = 0; row < result.Rows; ++row)
            {
                var values = primaryKey.Select((_, i) => Convert.ToString(result.Value(row, i), System.Globalization.CultureInfo.InvariantCulture) ?? "").ToList();
                selectedRows.Add(string.Join("\u001f", values));
                var group = new DatabaseKey(groupKey.Select(g => Convert.ToInt64(result.Value(row, primaryKey.FindIndex(p => p.ColumnName.Equals(g.ColumnName, StringComparison.OrdinalIgnoreCase))))));
                if (!groupSet.Contains(group))
                    groupSet.Add(group);
            }
            groups = groupSet;
        }
        else
        {
            if (input.Key is not { Count: > 0 })
                throw new McpToolException($"{operation} requires key or where");
            if (input.Key.Count == primaryKey.Count && primaryKey.Count > groupKey.Count)
            {
                // the full primary key: exactly one row
                selectedRows = new() { string.Join("\u001f", input.Key.Select(k => k.ToString(System.Globalization.CultureInfo.InvariantCulture))) };
                groups = new() { new DatabaseKey(groupKey.Select(g => input.Key[primaryKey.FindIndex(p => p.ColumnName.Equals(g.ColumnName, StringComparison.OrdinalIgnoreCase))])) };
            }
            else if (input.Key.Count == groupKey.Count)
            {
                var group = new DatabaseKey(input.Key);
                var existing = await TableLoad.LoadForEdit(tableDataProvider, commentGenerator, definition.Id, null, null, null, new[] { group });
                var count = existing?.Entities.Count ?? 0;
                if (count > 1)
                    throw new McpToolException($"The key selects all {count} rows of this {definition.TableName} group; pass the full primary key " +
                                               $"({string.Join(", ", primaryKey.Select(c => c.ColumnName))}) or a 'where' to pick the row(s).");
                selectedRows = existing?.Entities.Select(e => string.Join("\u001f", PrimaryKeyValues(definition, e))).ToHashSet() ?? new();
                groups = new() { group };
            }
            else
                throw new McpToolException($"The key of {definition.TableName} is ({string.Join(", ", primaryKey.Select(c => c.ColumnName))}) or the group ({string.Join(", ", groupKey.Select(c => c.ColumnName))}); got {input.Key.Count} value(s).");
        }

        if (groups.Count == 0 || selectedRows.Count == 0)
            throw new McpToolException("No rows matched the given key/where");
        return (groups, selectedRows);
    }

    private async Task<IQuery> GenerateDelete(DatabaseTableDefinitionJson definition, TableChangeInput input)
    {
        if (definition.RecordMode == RecordMode.MultiRecord)
        {
            // only the selected rows go: a full primary key deleted the whole group
            var (groups, selectedRows) = await SelectMultiRecordRows(definition, input, "Delete");
            var data = await TableLoad.LoadForEdit(tableDataProvider, commentGenerator, definition.Id, null, null, null, groups.ToArray());
            if (data == null || data.Entities.Count == 0)
                throw new McpToolException("No rows matched the given key/where");
            var remaining = data.Entities.Where(e => !selectedRows.Contains(string.Join("\u001f", PrimaryKeyValues(definition, e)))).ToList();
            if (remaining.Count == data.Entities.Count)
                throw new McpToolException("No rows matched the given key/where");
            return queryGenerator.GenerateQuery(groups, null, new DatabaseTableData(definition, remaining));
        }

        if (input.Where != null)
            throw new McpToolException("Delete takes a key here (where is supported for multi-record tables only)");
        if (input.Key is not { Count: > 0 })
            throw new McpToolException("Delete requires key");
        var key = new DatabaseKey(input.Key);
        if (definition.RecordMode == RecordMode.SingleRow && input.Key.Count < definition.PrimaryKey.Count)
        {
            // a partial key deletes every row starting with it (all equipment sets of a creature) - only when it is one
            var conditions = definition.PrimaryKey.Take(input.Key.Count)
                .Select((column, i) => $"`{column.ColumnName}` = {input.Key[i].ToString(System.Globalization.CultureInfo.InvariantCulture)}");
            var count = await queryExecutor.ExecuteSelectSql(definition,
                $"SELECT COUNT(*) FROM `{definition.TableName}` WHERE {string.Join(" AND ", conditions)}");
            var rows = count.Rows > 0 ? Convert.ToInt64(count.Value(0, 0)) : 0;
            if (rows > 1)
                throw new McpToolException($"The key matches {rows} rows of {definition.TableName}; pass the full primary key " +
                                           $"({string.Join(", ", definition.PrimaryKey.Select(c => c.ColumnName))}).");
            if (rows == 0)
                throw new McpToolException($"No row of {definition.TableName} matches the key.");
            // the delete query takes the full key (a partial one crashed with "Nullable object must have a value")
            var keyColumns = string.Join(", ", definition.PrimaryKey.Select(c => $"`{c.ColumnName}`"));
            var full = await queryExecutor.ExecuteSelectSql(definition,
                $"SELECT {keyColumns} FROM `{definition.TableName}` WHERE {string.Join(" AND ", conditions)} LIMIT 2");
            if (full.Rows != 1)
                throw new McpToolException($"No single row of {definition.TableName} matches the key.");
            key = new DatabaseKey(Enumerable.Range(0, definition.PrimaryKey.Count).Select(i => Convert.ToInt64(full.Value(0, i))));
        }
        return queryGenerator.GenerateDeleteQuery(definition, key);
    }

    private DatabaseKey ResolveKey(DatabaseTableDefinitionJson definition, TableChangeInput input, Dictionary<string, JsonElement> fields)
    {
        if (input.Key is { Count: > 0 })
            return new DatabaseKey(input.Key);

        // the editor's entity key is the group key (one creature of creature_questender, not creature+quest); the
        // other primary key columns are ordinary fields of the row. The full primary key gave "partial key" errors.
        IReadOnlyList<ColumnFullName> primaryKey = definition.GroupByKeys is { Count: > 0 } groupKeys
            ? groupKeys.ToList()
            : definition.PrimaryKey?.ToList() ?? new List<ColumnFullName>();
        if (primaryKey.Count == 0)
            throw new McpToolException("Table has no primary key definition; pass key explicitly");

        var keyValues = new List<long>();
        foreach (var keyColumn in primaryKey)
        {
            var (_, element) = fields.FirstOrDefault(f => ColumnFullName.Parse(f.Key) == keyColumn);
            if (element.ValueKind is JsonValueKind.Number)
                keyValues.Add(element.GetInt64());
            else if (element.ValueKind is JsonValueKind.String && long.TryParse(element.GetString(), out var parsed))
                keyValues.Add(parsed);
            else
                throw new McpToolException($"Primary key column '{keyColumn}' not found in fields; pass key explicitly");
        }
        return new DatabaseKey(keyValues);
    }

    private void ApplyFields(DatabaseTableDefinitionJson definition, DatabaseEntity entity, Dictionary<string, JsonElement> fields)
    {
        foreach (var (columnName, value) in fields)
        {
            var fullName = ColumnFullName.Parse(columnName);
            if (!definition.TableColumns.TryGetValue(fullName, out var columnDefinition))
                throw new McpToolException($"Unknown column '{columnName}' (see table_describe)");
            if (entity.GetCell(fullName) == null)
                throw new McpToolException($"Column '{columnName}' is not editable on this row");

            try
            {
                // the cell's own type decides (a text column with a parameter type like IconNameParameter was parsed
                // as a number); null is allowed for nullable columns; a date string fills a unix-timestamp column
                var cell = entity.GetCell(fullName);
                if (value.ValueKind == JsonValueKind.Null)
                {
                    if (!columnDefinition.CanBeNull)
                        throw new McpToolException($"Column '{columnName}' cannot be NULL");
                    switch (cell)
                    {
                        case DatabaseField<string> s: s.Current.SetNull(); break;
                        case DatabaseField<long> l: l.Current.SetNull(); break;
                        case DatabaseField<float> f: f.Current.SetNull(); break;
                        default: throw new McpToolException($"Column '{columnName}' cannot be set to NULL here");
                    }
                }
                else if (cell is DatabaseField<string>)
                    entity.SetTypedCellOrThrow(fullName, value.ValueKind == JsonValueKind.String ? value.GetString() : value.GetRawText());
                else if (cell is DatabaseField<float>)
                    entity.SetTypedCellOrThrow(fullName, value.ValueKind == JsonValueKind.String
                        ? float.Parse(value.GetString()!, System.Globalization.CultureInfo.InvariantCulture)
                        : value.GetSingle());
                else if (value.ValueKind == JsonValueKind.String)
                {
                    var text = value.GetString()!;
                    if (long.TryParse(text, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var number))
                        entity.SetTypedCellOrThrow(fullName, number);
                    else if (DateTime.TryParse(text, System.Globalization.CultureInfo.InvariantCulture,
                                 System.Globalization.DateTimeStyles.AssumeLocal, out var date))
                        entity.SetTypedCellOrThrow(fullName, new DateTimeOffset(date).ToUnixTimeSeconds());
                    else
                        throw new McpToolException($"Column '{columnName}' expects a number, got \"{text}\"");
                }
                else
                    entity.SetTypedCellOrThrow(fullName, value.GetInt64());
            }
            catch (Exception e) when (e is not McpToolException)
            {
                throw new McpToolException($"Cannot set column '{columnName}' (type {columnDefinition.ValueType}): {e.Message}");
            }
        }
    }
}

public sealed class TableOpenEditorInput
{
    [Description("Table name, i.e. 'creature_template'")]
    public required string Table { get; init; }

    [Description("Optional primary key value(s) of the record to open (i.e. a creature entry)")]
    public List<long>? Key { get; init; }
}

[AutoRegister]
[SingleInstance]
public class TableOpenEditorTool : McpTool<TableOpenEditorInput, string>
{
    private readonly ITableDefinitionProvider definitionProvider;
    private readonly ITableOpenService tableOpenService;
    private readonly IEventAggregator eventAggregator;
    private readonly ISolutionItemNameRegistry nameRegistry;

    public TableOpenEditorTool(ITableDefinitionProvider definitionProvider,
        ITableOpenService tableOpenService,
        IEventAggregator eventAggregator,
        ISolutionItemNameRegistry nameRegistry)
    {
        this.definitionProvider = definitionProvider;
        this.tableOpenService = tableOpenService;
        this.eventAggregator = eventAggregator;
        this.nameRegistry = nameRegistry;
    }

    public override string Name => "table_open_editor";
    public override string Description => "Opens the generic table editor document for a table (optionally focused on a given record) in the editor UI, as if the user opened it themselves.";
    public override bool Mutating => true;

    protected override async Task<string> Execute(TableOpenEditorInput input, CancellationToken token)
    {
        var definition = TableResolver.Resolve(definitionProvider, input.Table);
        ISolutionItem? item;
        // without a key, a template/multi-record table opens the record picker - a dialog the user must answer
        if (input.Key is not { Count: > 0 } && definition.RecordMode != RecordMode.SingleRow)
            throw new McpToolException($"{definition.TableName} opens one record at a time: pass its key " +
                                       $"({string.Join(", ", definition.GroupByKeys.Select(k => k.ColumnName))}).");
        if (input.Key is { Count: > 0 })
            item = await tableOpenService.Create(definition, new DatabaseKey(input.Key));
        else
            item = await tableOpenService.TryCreate(definition);

        if (item == null)
            throw new McpToolException("Could not create an editor for this table (cancelled or unsupported)");

        eventAggregator.GetEvent<EventRequestOpenItem>().Publish(item);
        return $"Opened {nameRegistry.GetName(item)}";
    }
}
