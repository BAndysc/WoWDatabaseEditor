using System;
using System.Collections.Generic;
using System.Globalization;
using WDE.Common.Services.QueryParser.Models;

namespace WDE.SqlInterpreter.Changes;

/// <summary>A row which an INSERT adds. A column which the statement doesn't name is 0.</summary>
/// <param name="Columns">of the statement</param>
/// <param name="Values">one for each column</param>
public readonly record struct SqlRow(IReadOnlyList<string> Columns, IReadOnlyList<object?> Values)
{
    public int IndexOf(string column)
    {
        for (int i = 0; i < Columns.Count; ++i)
            if (Columns[i].Equals(column, StringComparison.OrdinalIgnoreCase))
                return i;
        return -1;
    }

    public long Number(string column) => IndexOf(column) is >= 0 and var index && SqlValues.TryNumber(Values[index], out var number) ? number : 0;

    public float Decimal(string column) => IndexOf(column) is >= 0 and var index ? SqlValues.Decimal(Values[index]) : 0;

    public string? Text(string column) => IndexOf(column) is >= 0 and var index ? Values[index] as string : null;
}

/// <summary>Values as the SQL reader returns them.</summary>
public static class SqlValues
{
    /// <returns>false = it isn't a number, or nobody knows it before the SQL runs</returns>
    public static bool TryNumber(object? value, out long number)
    {
        number = value switch
        {
            long whole => whole,
            ulong big => unchecked((long)big),
            float some => (long)some,
            string text when long.TryParse(text, CultureInfo.InvariantCulture, out var parsed) => parsed,
            UnknownSqlThing { Raw: ['0', 'x' or 'X', .. var digits] } when long.TryParse(digits, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var parsed) => parsed,
            _ => 0
        };
        return number != 0 || value is null or "" or 0L or 0UL or 0f or "0" or UnknownSqlThing { Raw: "0x0" or "0x00" };
    }

    public static float Decimal(object? value) => value switch
    {
        long number => number,
        float number => number,
        string text when float.TryParse(text, CultureInfo.InvariantCulture, out var number) => number,
        _ => 0
    };
}
