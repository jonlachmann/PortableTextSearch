using System.Linq.Expressions;
using System.Reflection;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Microsoft.EntityFrameworkCore.Storage;
using PortableTextSearch;

namespace PortableTextSearch.Query;

internal sealed class SqliteMatchExpression : SqlExpression
{
    private static readonly ConstructorInfo QuoteConstructor =
        typeof(SqliteMatchExpression).GetConstructor(
            [typeof(SqlExpression), typeof(SqlExpression), typeof(bool), typeof(RelationalTypeMapping)])
        ?? throw new InvalidOperationException("Unable to locate SqliteMatchExpression quoting constructor.");

    public SqliteMatchExpression(SqlExpression match, SqlExpression pattern, bool isLike, RelationalTypeMapping typeMapping)
        : base(typeof(bool), typeMapping)
    {
        Match = match;
        Pattern = pattern;
        IsLike = isLike;
    }

    public SqlExpression Match { get; }

    public SqlExpression Pattern { get; }

    /// <summary>Whether the pattern is a LIKE one, for a value shorter than the trigram index finds, rather than a phrase.</summary>
    public bool IsLike { get; }

    protected override Expression VisitChildren(ExpressionVisitor visitor)
    {
        var visitedMatch = visitor.Visit(Match);
        var visitedPattern = visitor.Visit(Pattern);
        ArgumentNullException.ThrowIfNull(visitedMatch);
        ArgumentNullException.ThrowIfNull(visitedPattern);
        var match = (SqlExpression)visitedMatch;
        var pattern = (SqlExpression)visitedPattern;

        return !ReferenceEquals(match, Match) || !ReferenceEquals(pattern, Pattern)
            ? new SqliteMatchExpression(match, pattern, IsLike, TypeMapping!)
            : this;
    }

    // Equal only with the same column and pattern: SqlExpression's own equality compares the type and type mapping alone,
    // so EF would take two searches for different values as one, and an OR of them dropped all but the first
    public override bool Equals(object? obj)
        => obj is SqliteMatchExpression other
           && base.Equals(other)
           && Match.Equals(other.Match)
           && Pattern.Equals(other.Pattern)
           && IsLike == other.IsLike;

    public override int GetHashCode()
        => HashCode.Combine(base.GetHashCode(), Match, Pattern, IsLike);

    protected override void Print(ExpressionPrinter expressionPrinter)
    {
        expressionPrinter.Visit(Match);
        expressionPrinter.Append(IsLike ? " LIKE " : " MATCH ");
        expressionPrinter.Visit(Pattern);
    }

#if !PORTABLETEXTSEARCH_EF8
    public override Expression Quote()
        => Expression.New(
            QuoteConstructor,
            Expression.Constant(Match, typeof(SqlExpression)),
            Expression.Constant(Pattern, typeof(SqlExpression)),
            Expression.Constant(IsLike),
            Expression.Constant(TypeMapping, typeof(RelationalTypeMapping)));
#endif
}
