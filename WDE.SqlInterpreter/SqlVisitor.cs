using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Antlr4.Runtime;
using Antlr4.Runtime.Misc;
using WDE.Common.Database;
using WDE.Common.Services.QueryParser.Models;
using WDE.SqlInterpreter.Extensions;

namespace WDE.SqlInterpreter
{
    internal class SqlVisitor : MySqlParserBaseVisitor<bool>
    {
        private readonly string? worldTableName;
        private readonly string? hotfixTableName;
        private readonly DataDatabaseType defaultContext;
        private Dictionary<string, object> variables = new();

        public SqlVisitor(string? worldTableName, string? hotfixTableName, DataDatabaseType defaultContext)
        {
            this.worldTableName = worldTableName;
            this.hotfixTableName = hotfixTableName;
            this.defaultContext = defaultContext;
        }
        
        private string GetOriginalText(ParserRuleContext context)
        {
            return context.Start.InputStream.GetText(new Interval(context.Start.StartIndex, context.Stop.StopIndex));
        }
        
        private bool TryParseSimpleCondition(MySqlParser.ExpressionContext context, out WhereCondition where)
        {
            where = null!;

            if (context is MySqlParser.PredicateExpressionContext pred &&
                pred.predicate() is MySqlParser.ExpressionAtomPredicateContext ePred &&
                ePred.expressionAtom() is MySqlParser.NestedExpressionAtomContext atom &&
                atom.expression().Length == 1)
                return TryParseSimpleCondition(atom.expression()[0], out where);
            
            if (context is MySqlParser.LogicalExpressionContext logical)
            {
                if (logical.logicalOperator().GetText() == "OR")
                {
                    List<EqualityWhereCondition> conditions = new List<EqualityWhereCondition>();
                    foreach (var expression in logical.expression())
                    {
                        if (!TryParseSimpleCondition(expression, out var subWhere))
                            return false;

                        conditions.AddRange(subWhere.Conditions);
                    }
                    where = new WhereCondition(conditions.ToArray());
                    return true;
                }
                else if (logical.logicalOperator().GetText() == "AND")
                {
                    // a = 1 AND b IN (2, 3) is a = 1 AND b = 2 OR a = 1 AND b = 3
                    var alternatives = new List<(List<string> columns, List<object?> values)> { (new(), new()) };
                    foreach (var expr in logical.expression())
                    {
                        if (!TryParseSimpleCondition(expr, out var subWhere))
                            return false;

                        // a AND b AND c is (a AND b) AND c: the left side already has two columns
                        alternatives = alternatives.SelectMany(_ => subWhere.Conditions, (left, right) =>
                            (left.columns.Concat(right.Columns).ToList(), left.values.Concat(right.Values).ToList())).ToList();
                    }

                    where = new WhereCondition(alternatives.Select(a =>
                        new EqualityWhereCondition(a.columns.ToArray(), a.values.ToArray(), GetOriginalText(logical))).ToArray());
                    return true;
                }
            }
            else if (context is MySqlParser.PredicateExpressionContext pec)
            {
                if (pec.predicate() is MySqlParser.BinaryComparisonPredicateContext bcpc)
                {
                    if (bcpc.comparisonOperator().GetText() != "=")
                        return false;

                    @where = new WhereCondition(new EqualityWhereCondition(bcpc.left.GetText().DropQuotes()!,
                        bcpc.right.GetText().ToType(variables), GetOriginalText(bcpc)));
                    return true;
                } else if (pec.predicate() is MySqlParser.InPredicateContext inc)
                {
                    if (inc.expressions() == null)
                        return false;

                    var subconditions = new EqualityWhereCondition[inc.expressions().expression().Length];
                    int index = 0;
                    foreach (var expr in inc.expressions().expression())
                    {
                        var value = expr.GetText().ToType(variables)!;
                        var subCondition = new EqualityWhereCondition(inc.predicate().GetText().DropQuotes()!,
                            value, GetOriginalText(inc));
                        subconditions[index++] = subCondition;
                    }
                    @where = new WhereCondition(subconditions);
                    return true;
                }
            }

            return false;
        }

        private bool ParseDatabaseTable(MySqlParser.UidContext[]? uids, out DatabaseTable tableName)
        {
            tableName = default;
            
            if (uids == null)
                return false;
            
            var tableNameId = uids[^1].GetText().DropQuotes();
            var databaseNameId = uids.Length >= 2 ? uids[^2].GetText().DropQuotes() : null;

            if (tableNameId == null)
                return false;

            if (databaseNameId == null)
            {
                tableName = new DatabaseTable(defaultContext, tableNameId);
                return true;
            }

            if (databaseNameId == worldTableName)
            {
                tableName = DatabaseTable.WorldTable(tableNameId);
                return true;
            }
            
            if (databaseNameId == hotfixTableName)
            {
                tableName = DatabaseTable.HotfixTable(tableNameId);
                return true;
            }

            return false;
        }
        
        public override bool VisitDeleteStatement(MySqlParser.DeleteStatementContext context)
        {
            if (!ReadDelete(context))
                NotUnderstood.Add(GetOriginalText(context));
            return base.VisitDeleteStatement(context);
        }

        private bool ReadDelete(MySqlParser.DeleteStatementContext context)
        {
            if (context.singleDeleteStatement() == null)
                return false;

            var identifiers = context.singleDeleteStatement().tableName().fullId().uid();

            if (!ParseDatabaseTable(identifiers, out var tableName))
                return false;

            if (!TryParseSimpleCondition(context.singleDeleteStatement().expression(), out var where))
                return false;
            
            Queries.Add(new DeleteQuery(tableName, where));
            return true;
        }

        public override bool VisitUpdateStatement(MySqlParser.UpdateStatementContext context)
        {
            if (!ReadUpdate(context))
                NotUnderstood.Add(GetOriginalText(context));
            return base.VisitUpdateStatement(context);
        }

        private bool ReadUpdate(MySqlParser.UpdateStatementContext context)
        {
            if (context.singleUpdateStatement() == null)
                return false;

            var identifiers = context.singleUpdateStatement().tableName().fullId().uid();
            
            if (!ParseDatabaseTable(identifiers, out var tableName))
                return false;
            
            if (context.singleUpdateStatement().updatedElement().Length == 0)
                return false;

            if (!TryParseSimpleCondition(context.singleUpdateStatement().expression(), out var where))
                return false;
            
            var updates = context.singleUpdateStatement().updatedElement()
                .Select(upd => new UpdateElement(upd.fullColumnName().GetText().DropQuotes()!,
                    upd.expression().GetText().ToType(variables)))
                .ToList();
            
            Queries.Add(new UpdateQuery(tableName, updates, where));
            return true;
        }
        
        public override bool VisitInsertStatement(MySqlParser.InsertStatementContext context)
        {
            if (!ReadInsert(context.tableName(), context.columns, context.insertStatementValue()))
                NotUnderstood.Add(GetOriginalText(context));
            return base.VisitInsertStatement(context);
        }

        public override bool VisitReplaceStatement(MySqlParser.ReplaceStatementContext context)
        {
            if (!ReadInsert(context.tableName(), context.columns, context.insertStatementValue()))
                NotUnderstood.Add(GetOriginalText(context));
            return base.VisitReplaceStatement(context);
        }

        private bool ReadInsert(MySqlParser.TableNameContext table, MySqlParser.UidListContext? columnList, MySqlParser.InsertStatementValueContext? values)
        {
            if (!ParseDatabaseTable(table.fullId().uid(), out var tableName))
                return false;

            if (columnList == null || values == null)
                return false;

            var columns = columnList.uid().Select(col => col.GetText().DropQuotes()!).ToList();

            // INSERT ... SELECT has none
            var lines = values.expressionsWithDefaults();
            if (lines.Length == 0 || lines.Any(line => line.expressionOrDefault().Length != columns.Count))
                return false;

            var inserts = lines
                .Select(line => (IReadOnlyList<object>)line.expressionOrDefault().Select(val => val.GetText().ToType(variables)).ToList())
                .ToList();
            Queries.Add(new InsertQuery(tableName, columns, inserts));
            return true;
        }

        public override bool VisitSetVariable(MySqlParser.SetVariableContext context)
        {
            for (int i = 0; i < context.expression().Length; ++i)
            {
                var variableName = context.variableClause(i).GetText();
                var expression = GetOriginalText(context.expression(i)).ToType(variables);
                if (expression != null)
                    variables[variableName] = expression;
            }
            return true;
        }

        public IEnumerable<InsertQuery> Inserts => Queries.Where(q => q is InsertQuery).Cast<InsertQuery>();
        public IEnumerable<UpdateQuery> Updates => Queries.Where(q => q is UpdateQuery).Cast<UpdateQuery>();
        public IEnumerable<DeleteQuery> Deletes => Queries.Where(q => q is DeleteQuery).Cast<DeleteQuery>();
        public List<string> NotUnderstood { get; } = new List<string>();
        public List<IBaseQuery> Queries { get; } = new List<IBaseQuery>();
    }
}