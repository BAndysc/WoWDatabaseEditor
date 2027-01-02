using System;
using System.Collections.Generic;
using System.Linq;
using WDE.Common.Database;
using WDE.DatabaseEditors.Data.Structs;

namespace WDE.DatabaseEditors.Data;

/// <summary>Definitions are for all databases of a core, and some of those are older than others: what the connected one doesn't have is taken out.</summary>
public static class OptionalDefinitionParts
{
    public static bool HasOptionalParts(this DatabaseTableDefinitionJson definition) =>
        definition.IsOptional || definition.Groups.Any(g => g.Fields.Any(f => f.IsOptional));

    /// <returns>the tables which tell what the database has</returns>
    public static IEnumerable<DatabaseTable> TablesWithOptionalParts(this DatabaseTableDefinitionJson definition)
    {
        var tables = definition.Groups.SelectMany(g => g.Fields).Where(f => f.IsOptional).Select(f => f.ForeignTable ?? definition.TableName);
        if (definition.IsOptional)
            tables = tables.Append(definition.TableName);
        return tables.Distinct(StringComparer.OrdinalIgnoreCase).Select(t => new DatabaseTable(definition.DataDatabaseType, t));
    }

    /// <summary>Takes the optional columns out which the database doesn't have.</summary>
    /// <param name="definition">is changed</param>
    /// <param name="columnsOf">the columns of a table, none = there is no such table, null = not known, then nothing is taken out</param>
    /// <returns>false = the database doesn't have the optional table</returns>
    public static bool FitTo(this DatabaseTableDefinitionJson definition, Func<DatabaseTable, IReadOnlySet<string>?> columnsOf)
    {
        if (definition.IsOptional && columnsOf(definition.Id) is { Count: 0 })
            return false;

        foreach (var group in definition.Groups)
            group.Fields = group.Fields.Where(IsThere).ToList();
        definition.Groups = definition.Groups.Where(g => g.Fields.Count > 0).ToList();
        return true;

        // (a missing table which is not optional is a fault to be told, as before)
        bool IsThere(DatabaseColumnJson column) => !column.IsOptional ||
            columnsOf(new DatabaseTable(definition.DataDatabaseType, column.ForeignTable ?? definition.TableName)) is not { Count: > 0 } columns || columns.Contains(column.DbColumnName);
    }
}
