using System;
using System.Linq;
using Antlr4.Runtime;
using WDE.SqlInterpreter.Extensions;

namespace WDE.SqlInterpreter;

internal static class SqlExpressions
{
    public static bool IsAnd(this MySqlParser.LogicalOperatorContext context) => context.AND() != null || context.GetText() == "&&";

    public static bool IsOr(this MySqlParser.LogicalOperatorContext context) => context.OR() != null || context.GetText() == "||";

    public static MySqlParser.ExpressionAtomContext? AtomOf(ParserRuleContext context)
    {
        if (context is MySqlParser.PredicateExpressionContext expression)
            context = expression.predicate();
        return (context as MySqlParser.ExpressionAtomPredicateContext)?.expressionAtom();
    }

    /// <summary>The parts of (a, b), null when it is something else.</summary>
    public static MySqlParser.ExpressionContext[]? RowOf(ParserRuleContext context) => (AtomOf(context) as MySqlParser.NestedExpressionAtomContext)?.expression();

    /// <summary>A column or a row of columns: false for everything which is calculated.</summary>
    public static bool TryParseColumns(ParserRuleContext context, out string[] columns)
    {
        ParserRuleContext[] names = RowOf(context) is { } row ? [.. row] : [context];
        columns = [.. names.Select(name => name.GetText().DropQuotes()!)];
        return Array.TrueForAll(names, name => AtomOf(name) is MySqlParser.FullColumnNameExpressionAtomContext or MySqlParser.ConstantExpressionAtomContext);
    }
}
