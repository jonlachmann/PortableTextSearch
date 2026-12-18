using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Microsoft.EntityFrameworkCore.Sqlite.Query.Internal;

namespace PortableTextSearch.Query;

internal sealed class PortableTextSearchSqliteQuerySqlGeneratorFactory(
    QuerySqlGeneratorDependencies dependencies) : IQuerySqlGeneratorFactory
{
    public QuerySqlGenerator Create() => new PortableTextSearchSqliteQuerySqlGenerator(dependencies);
}

// Built on SQLite's own generator, which handles what the base one leaves to providers: JSON columns, LIMIT/OFFSET
#pragma warning disable EF1001
internal sealed class PortableTextSearchSqliteQuerySqlGenerator(
    QuerySqlGeneratorDependencies dependencies) : SqliteQuerySqlGenerator(dependencies)
{
    protected override Expression VisitExtension(Expression extensionExpression)
    {
        if (extensionExpression is not SqliteMatchExpression matchExpression)
        {
            return base.VisitExtension(extensionExpression);
        }

        Visit(matchExpression.Match);
        Sql.Append(matchExpression.IsLike ? " LIKE " : " MATCH ");
        Visit(matchExpression.Pattern);
        if (matchExpression.IsLike)
        {
            Sql.Append($" ESCAPE '{Internal.TextSearchPatternCompiler.LikeEscape}'");
        }

        return matchExpression;
    }
}
#pragma warning restore EF1001
