using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Microsoft.EntityFrameworkCore.Storage;

namespace PortableTextSearch.Query;

/// <summary>
/// Removes the join EF reads a type that shares its table (table splitting) through: a LEFT JOIN of the table to itself
/// on its primary key. Each row matches only itself, and a row that isn't there leaves both sides empty, so the joined
/// columns can be read from the row the join starts from. A filter across both types is then a filter on one row, which
/// can use the table's indexes: an OR of text searches over two types sharing a table is read by PostgreSQL's trigram
/// indexes, where across the join it reads every row. Columns are found by their table alias, which EF keeps unique
/// across a query.
/// </summary>
internal sealed class TableSplittingJoinFolder : ExpressionVisitor
{
    /// <summary>Fold the self-joins of a query. An UPDATE or DELETE is left as it is: its target can be the joined alias.</summary>
    public static Expression Fold(Expression query)
        => query is SelectExpression ? new TableSplittingJoinFolder().Visit(query) : query;

    protected override Expression VisitExtension(Expression node)
    {
        var visited = base.VisitExtension(node);
        return visited is SelectExpression select ? FoldSelfJoins(select) : visited;
    }

    private static SelectExpression FoldSelfJoins(SelectExpression select)
    {
        while (FindSelfJoin(select) is { } found)
        {
            var innerAlias = found.Join.Table.Alias!;
#if PORTABLETEXTSEARCH_EF8
            var rewriter = new AliasRewriter(innerAlias, found.Outer, select);
#else
            var rewriter = new AliasRewriter(innerAlias, found.OuterAlias);
#endif
            var rewritten = (SelectExpression)rewriter.Visit(select);
            var tables = rewritten.Tables.Where(table => !(table is JoinExpressionBase joined && joined.Table.Alias == innerAlias)).ToList();
#if PORTABLETEXTSEARCH_EF8
            select = rewritten.Update(rewritten.Projection, tables, rewritten.Predicate, rewritten.GroupBy, rewritten.Having,
                rewritten.Orderings, rewritten.Limit, rewritten.Offset);
#else
            select = rewritten.Update(tables, rewritten.Predicate, rewritten.GroupBy, rewritten.Having, rewritten.Projection,
                rewritten.Orderings, rewritten.Offset, rewritten.Limit);
#endif
        }

        return select;
    }

    /// <summary>The join to fold, and the table it starts from: as the query lists it (a join when it is joined itself),
    /// and its alias.</summary>
    private sealed record SelfJoin(JoinExpressionBase Join, TableExpressionBase Outer, string OuterAlias);

    /// <summary>Find a LEFT JOIN of a plain table to one read before it in the same query, on exactly the table's primary
    /// key. An INNER JOIN isn't folded: it drops the rows where the table it starts from is empty.</summary>
    private static SelfJoin? FindSelfJoin(SelectExpression select)
    {
        foreach (var join in select.Tables.OfType<LeftJoinExpression>())
        {
            if (join.Table is not TableExpression inner || inner.Table is not ITable { PrimaryKey: { } primaryKey })
            {
                continue;
            }

            var keyColumns = primaryKey.Columns.Select(column => column.Name).ToHashSet();
            foreach (var outer in select.Tables)
            {
                if (outer == join)
                {
                    break;
                }

                var outerTable = outer is JoinExpressionBase outerJoin ? outerJoin.Table : outer;
                if (outerTable is TableExpression table && table.Name == inner.Name && table.Schema == inner.Schema
                    && JoinsOnKey(join.JoinPredicate, table.Alias, inner.Alias, keyColumns))
                {
                    return new SelfJoin(join, outer, table.Alias);
                }
            }
        }

        return null;
    }

    /// <summary>Check whether the predicate equates each key column of one alias with the same column of the other, and
    /// nothing else.</summary>
    private static bool JoinsOnKey(SqlExpression predicate, string outerAlias, string innerAlias, HashSet<string> keyColumns)
    {
        var equated = new HashSet<string>();
        return CollectKeyEquations(predicate, outerAlias, innerAlias, equated) && equated.SetEquals(keyColumns);
    }

    /// <summary>Add the column each equation of the predicate equates across the two aliases; false when the predicate
    /// holds anything else.</summary>
    private static bool CollectKeyEquations(SqlExpression predicate, string outerAlias, string innerAlias, HashSet<string> equated)
    {
        if (predicate is SqlBinaryExpression { OperatorType: ExpressionType.AndAlso } and)
        {
            return CollectKeyEquations(and.Left, outerAlias, innerAlias, equated)
                   && CollectKeyEquations(and.Right, outerAlias, innerAlias, equated);
        }

        if (predicate is not SqlBinaryExpression { OperatorType: ExpressionType.Equal, Left: ColumnExpression left, Right: ColumnExpression right }
            || left.Name != right.Name)
        {
            return false;
        }

        var acrossAliases = left.TableAlias == outerAlias && right.TableAlias == innerAlias
                            || left.TableAlias == innerAlias && right.TableAlias == outerAlias;
        if (!acrossAliases)
        {
            return false;
        }

        equated.Add(left.Name);
        return true;
    }

    /// <summary>Read every column of the joined alias from the outer table instead.</summary>
#if PORTABLETEXTSEARCH_EF8
    private sealed class AliasRewriter(string innerAlias, TableExpressionBase outer, SelectExpression select) : ExpressionVisitor
#else
    private sealed class AliasRewriter(string innerAlias, string outerAlias) : ExpressionVisitor
#endif
    {
        protected override Expression VisitExtension(Expression node)
            => node is ColumnExpression column && column.TableAlias == innerAlias
                ? Reread(column)
                : base.VisitExtension(node);

        private ColumnExpression Reread(ColumnExpression column)
#if PORTABLETEXTSEARCH_EF8
            => select.CreateColumnExpression(outer, column.Name, column.Type, column.TypeMapping, column.IsNullable);
#elif PORTABLETEXTSEARCH_EF10
            => new(column.Name, outerAlias, column.Column, column.Type, column.TypeMapping, column.IsNullable);
#else
            => new(column.Name, outerAlias, column.Type, column.TypeMapping, column.IsNullable);
#endif
    }
}

/// <summary>The provider's SQL generator, given the query with its table-splitting joins folded.</summary>
internal sealed class TableSplittingFoldingQuerySqlGenerator(QuerySqlGeneratorDependencies dependencies, QuerySqlGenerator inner)
    : QuerySqlGenerator(dependencies)
{
    public override IRelationalCommand GetCommand(Expression queryExpression)
        => inner.GetCommand(TableSplittingJoinFolder.Fold(queryExpression));
}
