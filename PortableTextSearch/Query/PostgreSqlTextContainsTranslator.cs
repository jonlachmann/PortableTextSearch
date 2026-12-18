using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Microsoft.EntityFrameworkCore.Storage;

namespace PortableTextSearch.Query;

internal static class PostgreSqlTextContainsTranslator
{
    /// <summary>Translate a search for the value as given, anywhere in the field and ignoring case: one ILIKE, its
    /// wildcards and escape character in the value searched as themselves. An empty or null value matches nothing.</summary>
    /// <remarks>The escape character is ! rather than a backslash, which Npgsql's reading of the SQL for its parameters
    /// takes for an escape inside a literal.</remarks>
    public static SqlExpression? Translate(
        ISqlExpressionFactory sqlExpressionFactory,
        IRelationalTypeMappingSource typeMappingSource,
        SqlExpression field,
        SqlExpression value)
    {
        var stringMapping = field.TypeMapping ?? value.TypeMapping ?? typeMappingSource.FindMapping(typeof(string))!;
        if (value is SqlConstantExpression constant)
        {
            var parsed = Internal.TextSearchPatternCompiler.Parse(constant.Value as string);
            if (parsed.IsNull || parsed.IsEmpty)
            {
                return sqlExpressionFactory.Constant(false, typeMappingSource.FindMapping(typeof(bool))!);
            }

            return BuildILike(sqlExpressionFactory, typeMappingSource, field, sqlExpressionFactory.Constant(EscapeLike(parsed.Text), stringMapping));
        }

        // A parameter's value is known only as the query runs: it is escaped there, and an empty one, whose pattern would
        // match every row, is ruled out beside it
        var escaped = value;
        foreach (var special in new[] { EscapeCharacter, "%", "_" })
        {
            escaped = sqlExpressionFactory.Function(
                "replace",
                [escaped, sqlExpressionFactory.Constant(special, stringMapping), sqlExpressionFactory.Constant(EscapeCharacter + special, stringMapping)],
                nullable: true,
                argumentsPropagateNullability: [true, false, false],
                typeof(string),
                stringMapping);
        }

        var like = BuildILike(sqlExpressionFactory, typeMappingSource, field, escaped);
        return like == null
            ? null
            : sqlExpressionFactory.AndAlso(
                sqlExpressionFactory.NotEqual(value, sqlExpressionFactory.Constant(string.Empty, stringMapping)),
                like);
    }

    private const string EscapeCharacter = "!";

    /// <summary>Escape what ILIKE reads as a wildcard or its escape character, so it is searched as itself.</summary>
    private static string EscapeLike(string value)
        => value.Replace(EscapeCharacter, EscapeCharacter + EscapeCharacter, StringComparison.Ordinal)
            .Replace("%", EscapeCharacter + "%", StringComparison.Ordinal)
            .Replace("_", EscapeCharacter + "_", StringComparison.Ordinal);

    private static SqlExpression? BuildILike(
        ISqlExpressionFactory sqlExpressionFactory,
        IRelationalTypeMappingSource typeMappingSource,
        SqlExpression field,
        SqlExpression value)
    {
        if (sqlExpressionFactory is not Npgsql.EntityFrameworkCore.PostgreSQL.Query.NpgsqlSqlExpressionFactory npgsqlSqlExpressionFactory)
        {
            return null;
        }

        var stringMapping = field.TypeMapping ?? value.TypeMapping ?? typeMappingSource.FindMapping(typeof(string));

        // Use format() to build the pattern so PostgreSQL sees a single parameter
        // and can use GIN trigram indexes. SQL concatenation ('% '|| @p || '%')
        // prevents the query planner from choosing the index.
        var pattern = sqlExpressionFactory.Function(
            "format",
            [
                sqlExpressionFactory.Constant("%%%s%%", stringMapping),
                sqlExpressionFactory.ApplyTypeMapping(value, stringMapping)
            ],
            nullable: true,
            argumentsPropagateNullability: [false, true],
            typeof(string),
            stringMapping);

        return npgsqlSqlExpressionFactory.ILike(
            sqlExpressionFactory.ApplyTypeMapping(field, stringMapping),
            pattern,
            sqlExpressionFactory.Constant(EscapeCharacter, stringMapping));
    }
}
