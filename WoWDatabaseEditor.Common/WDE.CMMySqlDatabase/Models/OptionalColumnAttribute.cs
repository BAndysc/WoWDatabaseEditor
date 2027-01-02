using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using LinqToDB.Data;
using LinqToDB.Mapping;

namespace WDE.CMMySqlDatabase.Models;

/// <summary>Only some databases have the column, e.g. older or newer ones. In the others the property keeps its initial value.</summary>
[AttributeUsage(AttributeTargets.Property)]
public class OptionalColumnAttribute(string name) : Attribute
{
    public string Name => name;
}

public static class OptionalColumns
{
    /// <returns>the mapping of the optional columns which the database has</returns>
    /// <param name="database">is asked for the columns</param>
    /// <param name="models">with <see cref="OptionalColumnAttribute"/></param>
    public static MappingSchema MappingFor(DataConnection database, params Type[] models)
    {
        var builder = new FluentMappingBuilder(new MappingSchema());
        foreach (var model in models)
        {
            var existing = ColumnsOf(database, model.GetCustomAttribute<TableAttribute>()!.Name!);
            foreach (var property in model.GetProperties())
                if (property.GetCustomAttribute<OptionalColumnAttribute>() is { } column && existing.Contains(column.Name))
                    builder.HasAttribute(property, new ColumnAttribute(column.Name));
        }
        return builder.Build().MappingSchema;
    }

    // the same for MySQL and SQLite
    private static HashSet<string> ColumnsOf(DataConnection database, string table)
    {
        using var rows = database.ExecuteReader($"SELECT * FROM `{table}` LIMIT 0");
        var reader = rows.Reader!;
        return Enumerable.Range(0, reader.FieldCount).Select(reader.GetName).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }
}
