using System.Collections.Generic;
using System.Linq;
using Antlr4.Runtime;
using WDE.SqlInterpreter.Changes;
using WDE.SqlInterpreter.Extensions;

namespace WDE.SqlInterpreter;

/// <summary>Reads comparisons of columns with values: =, !=, &lt;, &gt;, BETWEEN and IN, with AND, OR and NOT.</summary>
/// <param name="variables">which the SQL has set</param>
internal sealed class RowFilterReader(Dictionary<string, object> variables)
{
    /// <returns>null = something else is asked, e.g. of another table</returns>
    public RowFilter? Read(MySqlParser.ExpressionContext? context) => context switch
    {
        MySqlParser.NotExpressionContext not => Read(not.expression()) is { } part ? new RowFilter.Not(part) : null,
        MySqlParser.LogicalExpressionContext logical when ReadAll(logical.expression()) is { } parts =>
            logical.logicalOperator().IsAnd() ? new RowFilter.All(parts) : logical.logicalOperator().IsOr() ? new RowFilter.Any(parts) : null,
        MySqlParser.PredicateExpressionContext predicate when SqlExpressions.RowOf(predicate) is [var nested] => Read(nested),
        MySqlParser.PredicateExpressionContext predicate => Read(predicate.predicate()),
        _ => null
    };

    private List<RowFilter>? ReadAll(IEnumerable<MySqlParser.ExpressionContext> expressions)
    {
        var parts = new List<RowFilter>();
        foreach (var expression in expressions)
            if (Read(expression) is { } part)
                parts.Add(part);
            else
                return null;
        return parts;
    }

    private RowFilter? Read(MySqlParser.PredicateContext predicate)
    {
        switch (predicate)
        {
            case MySqlParser.BinaryComparisonPredicateContext binary when ComparisonOf(binary.comparisonOperator().GetText()) is { } comparison && ColumnOf(binary.left) is { } column:
                return Compare(column, comparison, binary.right);
            case MySqlParser.BetweenPredicateContext between when ColumnOf(between.predicate(0)) is { } column:
                if (Compare(column, SqlComparison.GreaterOrEqual, between.predicate(1)) is not { } from || Compare(column, SqlComparison.LessOrEqual, between.predicate(2)) is not { } to)
                    return null;
                return Negated(new RowFilter.All([from, to]), between.NOT() != null);
            case MySqlParser.InPredicateContext { } list when list.expressions() is { } values && ColumnOf(list.predicate()) is { } column:
                var equal = values.expression().Select(value => Compare(column, SqlComparison.Equal, value)).ToList();
                return equal.Contains(null) ? null : Negated(new RowFilter.Any(equal!), list.NOT() != null);
            default:
                return null;
        }
    }

    private static RowFilter Negated(RowFilter filter, bool isNot) => isNot ? new RowFilter.Not(filter) : filter;

    private static string? ColumnOf(ParserRuleContext context) => SqlExpressions.RowOf(context) == null && SqlExpressions.TryParseColumns(context, out var columns) ? columns[0] : null;

    /// <returns>null = the value is another column, or is calculated</returns>
    private RowFilter.Compare? Compare(string column, SqlComparison comparison, ParserRuleContext value)
    {
        var text = value.GetText();
        if (text.StartsWith('`') || SqlExpressions.AtomOf(value) is MySqlParser.FullColumnNameExpressionAtomContext)
            return null;
        var read = text.ToType(variables);
        if (SqlValues.TryNumber(read, out var number))
            return read is null or float ? null : new RowFilter.Compare(column, comparison, number);
        return read is string name && !name.StartsWith('@') ? new RowFilter.Compare(column, comparison, null) : null;
    }

    private static SqlComparison? ComparisonOf(string text) => text switch
    {
        "=" => SqlComparison.Equal,
        "!=" or "<>" => SqlComparison.NotEqual,
        "<" => SqlComparison.Less,
        "<=" => SqlComparison.LessOrEqual,
        ">" => SqlComparison.Greater,
        ">=" => SqlComparison.GreaterOrEqual,
        _ => null
    };
}
