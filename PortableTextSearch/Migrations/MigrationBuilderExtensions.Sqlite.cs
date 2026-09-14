using Microsoft.EntityFrameworkCore.Migrations;
using PortableTextSearch.Internal;

namespace PortableTextSearch.Migrations;

/// <summary>
/// SQLite migration helpers for portable text search.
/// </summary>
public static partial class MigrationBuilderExtensions
{
    /// <summary>
    /// Emits SQL to create an SQLite FTS5 virtual table and synchronization triggers for a base table.
    /// </summary>
    /// <param name="migrationBuilder">The migration builder.</param>
    /// <param name="table">The base table name.</param>
    /// <param name="columns">The text columns included in the FTS index.</param>
    /// <param name="virtualTableName">An optional FTS5 virtual table name override.</param>
    /// <param name="contentRowIdColumn">
    /// The entity key column copied into the FTS table's unindexed key column.
    /// The parameter name is preserved for source compatibility.
    /// </param>
    /// <returns>The same migration builder for chaining.</returns>
    public static MigrationBuilder CreateSqliteTextSearchIndex(
        this MigrationBuilder migrationBuilder,
        string table,
        IReadOnlyList<string> columns,
        string? virtualTableName = null,
        string contentRowIdColumn = "Id")
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);

        var definition = SqliteTextSearchMigrationDefinition.Create(table, columns, virtualTableName, contentRowIdColumn);

        foreach (var statement in definition.CreateStatements)
        {
            migrationBuilder.Sql(statement);
        }

        return migrationBuilder;
    }

    /// <summary>
    /// Emits SQL to drop an SQLite FTS5 virtual table and its synchronization triggers.
    /// </summary>
    /// <param name="migrationBuilder">The migration builder.</param>
    /// <param name="table">The base table name.</param>
    /// <param name="columns">The text columns previously included in the FTS index.</param>
    /// <param name="virtualTableName">An optional FTS5 virtual table name override.</param>
    /// <param name="contentRowIdColumn">
    /// The entity key column copied into the FTS table's unindexed key column.
    /// The parameter name is preserved for source compatibility.
    /// </param>
    /// <returns>The same migration builder for chaining.</returns>
    public static MigrationBuilder DropSqliteTextSearchIndex(
        this MigrationBuilder migrationBuilder,
        string table,
        IReadOnlyList<string> columns,
        string? virtualTableName = null,
        string contentRowIdColumn = "Id")
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);

        var definition = SqliteTextSearchMigrationDefinition.Create(table, columns, virtualTableName, contentRowIdColumn);

        foreach (var statement in definition.DropStatements)
        {
            migrationBuilder.Sql(statement);
        }

        return migrationBuilder;
    }
}
