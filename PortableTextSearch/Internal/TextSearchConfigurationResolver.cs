using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using PortableTextSearch.Configuration;

namespace PortableTextSearch.Internal;

internal readonly record struct TextSearchTableKey(string Table, string? Schema);

internal sealed record TextSearchTableConfiguration(
    string Table,
    string? Schema,
    IReadOnlyList<string> SearchColumns,
    string? KeyColumnName,
    string? SqliteTokenizer)
{
    public TextSearchTableConfiguration Merge(IReadOnlyList<string> additionalColumns)
        => this with
        {
            SearchColumns = SearchColumns
                .Concat(additionalColumns)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(columnName => columnName, StringComparer.Ordinal)
                .ToArray()
        };

    public bool Matches(TextSearchTableConfiguration other)
        => string.Equals(Table, other.Table, StringComparison.Ordinal)
           && string.Equals(Schema, other.Schema, StringComparison.Ordinal)
           && string.Equals(KeyColumnName, other.KeyColumnName, StringComparison.Ordinal)
           && string.Equals(SqliteTokenizer, other.SqliteTokenizer, StringComparison.Ordinal)
           && SearchColumns.SequenceEqual(other.SearchColumns, StringComparer.Ordinal);
}

/// <summary>
/// Resolves the text search configuration (searchable columns and key column) per mapped table from a model.
/// Shared by the model differ and the SQLite migration SQL generator so both see the same shape.
/// </summary>
internal static class TextSearchConfigurationResolver
{
    public static Dictionary<TextSearchTableKey, TextSearchTableConfiguration> Resolve(
        IModel? model,
        string providerName)
    {
        var configurations = new Dictionary<TextSearchTableKey, TextSearchTableConfiguration>();
        if (model is null)
        {
            return configurations;
        }

        foreach (var entityType in model.GetEntityTypes())
        {
            var tableName = entityType.GetTableName();
            if (string.IsNullOrWhiteSpace(tableName))
            {
                continue;
            }

            var schema = entityType.GetSchema();
            if (providerName == ProviderNames.Sqlite && !string.IsNullOrEmpty(schema))
            {
                continue;
            }

            var storeObject = StoreObjectIdentifier.Table(tableName, schema);
            var searchColumns = entityType.GetTextSearchProperties()
                .Select(propertyName => entityType.FindProperty(propertyName))
                .Where(property => property is not null)
                .Select(property => property!.GetColumnName(storeObject))
                .Where(columnName => !string.IsNullOrWhiteSpace(columnName))
                .Select(columnName => columnName!)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(columnName => columnName, StringComparer.Ordinal)
                .ToArray();

            if (searchColumns.Length == 0)
            {
                continue;
            }

            var key = new TextSearchTableKey(tableName, schema);
            if (configurations.TryGetValue(key, out var existing))
            {
                configurations[key] = existing.Merge(searchColumns);
                continue;
            }

            configurations[key] = new TextSearchTableConfiguration(
                tableName,
                schema,
                searchColumns,
                GetKeyColumnName(entityType, storeObject, providerName),
                providerName == ProviderNames.Sqlite ? entityType.GetSqliteTokenizer() : null);
        }

        return configurations;
    }

    private static string? GetKeyColumnName(
        IEntityType entityType,
        StoreObjectIdentifier storeObject,
        string providerName)
    {
        if (providerName == ProviderNames.Npgsql)
        {
            return null;
        }

        var primaryKey = entityType.FindPrimaryKey();
        if (primaryKey?.Properties.Count != 1)
        {
            throw new InvalidOperationException(
                $"SQLite text search on entity '{entityType.DisplayName()}' requires a single-column primary key.");
        }

        var keyColumnName = primaryKey.Properties[0].GetColumnName(storeObject);
        if (string.IsNullOrWhiteSpace(keyColumnName))
        {
            throw new InvalidOperationException(
                $"SQLite text search on entity '{entityType.DisplayName()}' requires a mapped primary key column.");
        }

        return keyColumnName;
    }
}
