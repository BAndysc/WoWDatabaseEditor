using System;
using System.Collections.Generic;
using System.Linq;

namespace WDE.SqlInterpreter.Changes;

public enum SqlComparison
{
    Equal,
    NotEqual,
    Less,
    LessOrEqual,
    Greater,
    GreaterOrEqual
}

/// <summary>A WHERE. Like in SQL there are three answers: null = not known.</summary>
public abstract record RowFilter
{
    /// <param name="valueOf">a column of the row (in lower case), null = not known</param>
    public abstract bool? Matches(Func<string, long?> valueOf);

    /// <summary>The ones which it asks for.</summary>
    public abstract IEnumerable<string> Columns { get; }

    /// <param name="Column">as it is in the SQL</param>
    /// <param name="Comparison">of the column with the value</param>
    /// <param name="Value">null = not a number</param>
    public sealed record Compare(string Column, SqlComparison Comparison, long? Value) : RowFilter
    {
        private readonly string key = Column.ToLowerInvariant();

        public override IEnumerable<string> Columns => [Column];

        public override bool? Matches(Func<string, long?> valueOf) => Value is not { } value || valueOf(key) is not { } actual ? null : Comparison switch
        {
            SqlComparison.Equal => actual == value,
            SqlComparison.NotEqual => actual != value,
            SqlComparison.Less => actual < value,
            SqlComparison.LessOrEqual => actual <= value,
            SqlComparison.Greater => actual > value,
            SqlComparison.GreaterOrEqual => actual >= value,
            _ => null
        };
    }

    public sealed record All(IReadOnlyList<RowFilter> Parts) : RowFilter
    {
        public override IEnumerable<string> Columns => Parts.SelectMany(p => p.Columns);

        public override bool? Matches(Func<string, long?> valueOf)
        {
            bool? result = true;
            foreach (var part in Parts)
                if (part.Matches(valueOf) is not { } matches)
                    result = null;
                else if (!matches)
                    return false;
            return result;
        }
    }

    public sealed record Any(IReadOnlyList<RowFilter> Parts) : RowFilter
    {
        public override IEnumerable<string> Columns => Parts.SelectMany(p => p.Columns);

        public override bool? Matches(Func<string, long?> valueOf)
        {
            bool? result = false;
            foreach (var part in Parts)
                if (part.Matches(valueOf) is not { } matches)
                    result = null;
                else if (matches)
                    return true;
            return result;
        }
    }

    public sealed record Not(RowFilter Part) : RowFilter
    {
        public override IEnumerable<string> Columns => Part.Columns;

        public override bool? Matches(Func<string, long?> valueOf) => !Part.Matches(valueOf);
    }
}
