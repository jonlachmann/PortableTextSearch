using System.Linq.Expressions;
using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Microsoft.EntityFrameworkCore.Storage;
using PortableTextSearch;
using PortableTextSearch.Configuration;
using PortableTextSearch.Internal;

namespace PortableTextSearch.Query;

internal static class SqliteTextContainsTranslator
{
#if !PORTABLETEXTSEARCH_EF8
    private static readonly ConstructorInfo TableExpressionConstructor =
        typeof(TableExpression).GetConstructor(
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
            binder: null,
            [typeof(string), typeof(ITableBase)],
            modifiers: null)
        ?? throw new InvalidOperationException("Unable to locate internal TableExpression(string, ITableBase) constructor.");
#endif

#if PORTABLETEXTSEARCH_EF8
    private static readonly ConstructorInfo SelectExpressionProjectionConstructor =
        typeof(SelectExpression).GetConstructor(
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
            binder: null,
            [typeof(TableExpressionBase), typeof(string), typeof(Type), typeof(RelationalTypeMapping), typeof(bool?), typeof(string), typeof(Type), typeof(RelationalTypeMapping)],
            modifiers: null)
        ?? throw new InvalidOperationException("Unable to locate internal SelectExpression(TableExpressionBase, ...) constructor.");
#else
    private static readonly ConstructorInfo SelectExpressionConstructor =
        typeof(SelectExpression).GetConstructor(
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
            binder: null,
            [
                typeof(string),
                typeof(List<TableExpressionBase>),
                typeof(SqlExpression),
                typeof(List<SqlExpression>),
                typeof(SqlExpression),
                typeof(List<ProjectionExpression>),
                typeof(bool),
                typeof(List<OrderingExpression>),
                typeof(SqlExpression),
                typeof(SqlExpression),
                typeof(ISet<string>),
                typeof(IReadOnlyDictionary<string, IAnnotation>),
                typeof(SqlAliasManager),
                typeof(bool)
            ],
            modifiers: null)
        ?? throw new InvalidOperationException("Unable to locate internal SelectExpression(alias, tables, ...) constructor.");

    private static readonly PropertyInfo IsMutableProperty =
        typeof(SelectExpression).GetProperty(
            "IsMutable",
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
        ?? throw new InvalidOperationException("Unable to locate SelectExpression.IsMutable.");
#endif

#if PORTABLETEXTSEARCH_EF8
    private static readonly MethodInfo CreateColumnExpressionMethod =
        typeof(SelectExpression).GetMethod(
            nameof(SelectExpression.CreateColumnExpression),
            BindingFlags.Instance | BindingFlags.Public,
            binder: null,
            [typeof(TableExpressionBase), typeof(string), typeof(Type), typeof(RelationalTypeMapping), typeof(bool?)],
            modifiers: null)
        ?? throw new InvalidOperationException("Unable to locate SelectExpression.CreateColumnExpression.");
#endif

    public static SqlExpression Translate(
        IModel model,
        ISqlExpressionFactory sqlExpressionFactory,
        IRelationalTypeMappingSource typeMappingSource,
        SqlExpression field,
        SqlExpression value,
        IReadOnlyList<string>? allColumnNames = null)
    {
        if (field is not ColumnExpression fieldColumn)
        {
            throw new InvalidOperationException(
                "SQLite text search requires a direct mapped string column access configured with HasTextSearch(...).");
        }

        // A constant is compiled here, once: a query of constants is cached as processed, and compiling its pattern again
        // on each run would quote it again. A parameter is compiled as it runs, its value known then
        var isLike = false;
        if (value is SqlConstantExpression constant)
        {
            var parsed = TextSearchPatternCompiler.Parse(constant.Value as string);
            if (parsed.IsNull || parsed.IsEmpty)
            {
                return sqlExpressionFactory.Constant(false);
            }

            var compiled = TextSearchPatternCompiler.CompileSqlite(parsed.Text);
            value = sqlExpressionFactory.Constant(compiled.Text);
            isLike = compiled.IsLike;
        }

        var searchInfo = ResolveFtsSearch(model, fieldColumn, allColumnNames);
        var ftsAlias = GetFtsAlias(searchInfo, fieldColumn);
        var keyTypeMapping = typeMappingSource.FindMapping(searchInfo.KeyProperty)!;
        var keyColumn = CreateKeyColumn(searchInfo, fieldColumn, keyTypeMapping);

        var projectedColumns = string.Join(
            ", ",
            new[] { SqlIdentifier.Quote(SqliteTextSearchMigrationDefinition.EntityKeyColumnName) }
                .Concat(searchInfo.SearchColumnNames.Select(SqlIdentifier.Quote)));
        var fromSql = new FromSqlExpression(
            ftsAlias,
            $"SELECT {projectedColumns} FROM {SqlIdentifier.Quote(searchInfo.VirtualTableName)}",
            Expression.Constant(Array.Empty<object>()));
#if PORTABLETEXTSEARCH_EF8
        var subquery = (SelectExpression)SelectExpressionProjectionConstructor.Invoke(
            [
                fromSql,
                SqliteTextSearchMigrationDefinition.EntityKeyColumnName,
                keyColumn.Type,
                keyColumn.TypeMapping!,
                false,
                SqliteTextSearchMigrationDefinition.EntityKeyColumnName,
                keyColumn.Type,
                keyColumn.TypeMapping!
            ]);
        var subqueryKeyColumn = (ColumnExpression)CreateColumnExpressionMethod.Invoke(
            subquery,
            [
                fromSql,
                SqliteTextSearchMigrationDefinition.EntityKeyColumnName,
                keyColumn.Type,
                keyColumn.TypeMapping!,
                false
            ])!;
        var subqueryFieldColumn = (ColumnExpression)CreateColumnExpressionMethod.Invoke(
            subquery,
            [
                fromSql,
                fieldColumn.Name,
                fieldColumn.Type,
                fieldColumn.TypeMapping!,
                fieldColumn.IsNullable
            ])!;
#else
        var subquery = (SelectExpression)SelectExpressionConstructor.Invoke(
            [
                null!,
                new List<TableExpressionBase> { fromSql },
                null!,
                new List<SqlExpression>(),
                null!,
                new List<ProjectionExpression>(),
                false,
                new List<OrderingExpression>(),
                null!,
                null!,
                new HashSet<string>(),
                null!,
                null!,
                true
            ]);
        var subqueryKeyColumn = new ColumnExpression(
            SqliteTextSearchMigrationDefinition.EntityKeyColumnName,
            ftsAlias,
            keyColumn.Type,
            keyColumn.TypeMapping!,
            nullable: false);
        var subqueryFieldColumn = new ColumnExpression(
            fieldColumn.Name,
            ftsAlias,
            fieldColumn.Type,
            fieldColumn.TypeMapping!,
            fieldColumn.IsNullable);
#endif
        var stringTypeMapping = fieldColumn.TypeMapping ?? value.TypeMapping ?? typeMappingSource.FindMapping(typeof(string));
        subquery.AddToProjection(subqueryKeyColumn);
        subquery.ApplyPredicate(new SqliteMatchExpression(
            subqueryFieldColumn.ApplyTypeMapping(stringTypeMapping!),
            sqlExpressionFactory.ApplyTypeMapping(value, stringTypeMapping),
            isLike,
            typeMappingSource.FindMapping(typeof(bool))!));
        // Finished, so it can't be changed in place: the query it is part of is cached, and the processor that compiles a
        // parameter's pattern on each run would otherwise leave the first run's pattern in it
        subquery.ApplyProjection();
#if !PORTABLETEXTSEARCH_EF8
        IsMutableProperty.SetValue(subquery, false);
#endif

        return sqlExpressionFactory.In(keyColumn, subquery);
    }

    private static SqliteFtsSearchInfo ResolveFtsSearch(
        IModel model,
        ColumnExpression fieldColumn,
        IReadOnlyList<string>? allColumnNames = null)
    {
        // Resolve the actual table name from the column expression to avoid matching
        // the wrong entity when multiple entities share the same column name
        // (e.g. both ContactAddress and LocalMessageRecipient have an "Email" column).
#if PORTABLETEXTSEARCH_EF8
        var sourceTableName = SourceTable(fieldColumn)?.Name;
#elif PORTABLETEXTSEARCH_EF10
        var sourceTableName = fieldColumn.Column?.Table?.Name;
#else
        // EF9 ColumnExpression exposes neither Table nor Column, so we rely on
        // allColumnNames to disambiguate when multiple entities match.
        string? sourceTableName = null;
#endif

        SqliteFtsSearchInfo? firstMatch = null;

        foreach (var entityType in model.GetEntityTypes())
        {
            var tableName = entityType.GetTableName();
            var schema = entityType.GetSchema();
            if (tableName is null || !string.IsNullOrEmpty(schema))
            {
                continue;
            }

            // Skip entities whose table name doesn't match the column's source table.
            if (sourceTableName is not null
                && !string.Equals(tableName, sourceTableName, StringComparison.Ordinal))
            {
                continue;
            }

            var storeObject = StoreObjectIdentifier.Table(tableName!, schema);
            var property = entityType.GetProperties()
                .FirstOrDefault(candidate =>
                    string.Equals(candidate.GetColumnName(storeObject), fieldColumn.Name, StringComparison.Ordinal));

            if (property is null)
            {
                continue;
            }

            if (!entityType.GetTextSearchProperties().Contains(property.Name, StringComparer.Ordinal))
            {
                continue;
            }

            // When multiple entities share the same column name, verify that this
            // entity also contains ALL other columns from the TextContainsAny call.
            if (allColumnNames is { Count: > 1 } && sourceTableName is null)
            {
                var textSearchProps = entityType.GetTextSearchProperties().ToHashSet(StringComparer.Ordinal);
                var allMatch = allColumnNames.All(colName =>
                {
                    var prop = entityType.GetProperties()
                        .FirstOrDefault(p => string.Equals(p.GetColumnName(storeObject), colName, StringComparison.Ordinal));
                    return prop is not null && textSearchProps.Contains(prop.Name);
                });
                if (!allMatch)
                {
                    // This entity doesn't have all columns — remember it as a fallback
                    // but keep looking for a better match.
                    firstMatch ??= BuildSearchInfo(entityType, tableName!, storeObject, property);
                    continue;
                }
            }

            return BuildSearchInfo(entityType, tableName!, storeObject, property);
        }

        if (firstMatch.HasValue)
        {
            return firstMatch.Value;
        }

        throw new InvalidOperationException(
            $"Column '{fieldColumn.Name}' on SQLite must be configured with HasTextSearch(...) before EF.Functions.TextContains can translate it.");
    }

    private static SqliteFtsSearchInfo BuildSearchInfo(
        IEntityType entityType,
        string tableName,
        StoreObjectIdentifier storeObject,
        IProperty matchedProperty)
    {
        var primaryKey = entityType.FindPrimaryKey();
        if (primaryKey?.Properties.Count != 1)
        {
            throw new InvalidOperationException(
                $"SQLite text search on entity '{entityType.DisplayName()}' requires a single-column primary key.");
        }

        var keyProperty = primaryKey.Properties[0];

        var keyColumnName = keyProperty.GetColumnName(storeObject);
        if (string.IsNullOrWhiteSpace(keyColumnName))
        {
            throw new InvalidOperationException(
                $"SQLite text search on entity '{entityType.DisplayName()}' requires a mapped primary key column.");
        }

        return new SqliteFtsSearchInfo(
            entityType,
            SqliteTextSearchNaming.GetDefaultVirtualTableName(tableName),
            entityType.GetTextSearchProperties()
                .Select(propertyName => entityType.FindProperty(propertyName)!)
                .Select(prop => prop.GetColumnName(storeObject)!)
                .ToArray(),
            keyProperty,
            keyColumnName);
    }

    private readonly record struct SqliteFtsSearchInfo(
        IEntityType EntityType,
        string VirtualTableName,
        IReadOnlyList<string> SearchColumnNames,
        IProperty KeyProperty,
        string KeyColumnName);

#if PORTABLETEXTSEARCH_EF8
    /// <summary>
    /// The table a column reads. A joined table comes wrapped in its join: a type that shares its table with another
    /// (table splitting) is read through a join of the table to itself.
    /// </summary>
    private static TableExpression? SourceTable(ColumnExpression column)
        => (column.Table is JoinExpressionBase join ? join.Table : column.Table) as TableExpression;

#endif
    private static string GetFtsAlias(SqliteFtsSearchInfo searchInfo, ColumnExpression fieldColumn)
    {
        var index = searchInfo.SearchColumnNames
            .Select((columnName, i) => new { columnName, i })
            .FirstOrDefault(entry => string.Equals(entry.columnName, fieldColumn.Name, StringComparison.Ordinal))
            ?.i ?? 0;

        return $"t{index}";
    }

    private static ColumnExpression CreateKeyColumn(
        SqliteFtsSearchInfo searchInfo,
        ColumnExpression fieldColumn,
        RelationalTypeMapping keyTypeMapping)
    {
#if PORTABLETEXTSEARCH_EF8
        if (SourceTable(fieldColumn) is not { } tableExpression)
        {
            throw new InvalidOperationException(
                "SQLite text search requires a direct mapped string column access configured with HasTextSearch(...).");
        }

        var outerSelect = (SelectExpression)SelectExpressionProjectionConstructor.Invoke(
            [
                tableExpression,
                searchInfo.KeyColumnName,
                searchInfo.KeyProperty.ClrType,
                keyTypeMapping,
                searchInfo.KeyProperty.IsNullable,
                searchInfo.KeyColumnName,
                searchInfo.KeyProperty.ClrType,
                keyTypeMapping
            ]);

        return (ColumnExpression)CreateColumnExpressionMethod.Invoke(
            outerSelect,
            [
                tableExpression,
                searchInfo.KeyColumnName,
                searchInfo.KeyProperty.ClrType,
                keyTypeMapping,
                searchInfo.KeyProperty.IsNullable
            ])!;
#else
        return new ColumnExpression(
            searchInfo.KeyColumnName,
            fieldColumn.TableAlias,
            searchInfo.KeyProperty.ClrType,
            keyTypeMapping,
            searchInfo.KeyProperty.IsNullable);
#endif
    }
}
