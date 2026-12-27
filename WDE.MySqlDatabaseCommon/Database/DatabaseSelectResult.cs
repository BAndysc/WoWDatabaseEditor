using System;
using System.Collections;
using System.Collections.Generic;
using WDE.Common.Database;

namespace WDE.MySqlDatabaseCommon.Database;

/// <summary>Rows read from a database</summary>
public class DatabaseSelectResult : IDatabaseSelectResult
{
    private readonly string[] columns;
    private readonly Type[] types;
    private readonly List<object?[]> rows;

    public DatabaseSelectResult(string[] columns, Type[] types, List<object?[]> rows)
    {
        this.columns = columns;
        this.types = types;
        this.rows = rows;
    }

    public int Columns => columns.Length;

    public int Rows => rows.Count;

    public string ColumnName(int index) => columns[index];

    public Type ColumnType(int index) => types[index];

    public object? Value(int row, int column) => rows[row][column];

    public T? Value<T>(int row, int column)
    {
        var value = rows[row][column];
        if (value == null)
            return default;
        if (value is T typed)
            return typed;
        // mysql returns e.g. a boxed uint for unsigned columns and unboxing to
        // a different numeric type throws, so convert when the types don't match
        return (T)Convert.ChangeType(value, Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T));
    }

    public bool IsNull(int row, int column) => rows[row][column] == null;

    public int ColumnIndex(string columnName)
    {
        for (int i = 0; i < columns.Length; ++i)
            if (columns[i] == columnName)
                return i;

        throw new Exception($"Column {columnName} not found. Have columns: " + string.Join(", ", columns));
    }

    public IEnumerator<int> GetEnumerator()
    {
        for (int i = 0; i < Rows; ++i)
            yield return i;
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
