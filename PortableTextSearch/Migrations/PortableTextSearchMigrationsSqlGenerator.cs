#pragma warning disable EF1001

using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Microsoft.EntityFrameworkCore.Sqlite.Migrations.Internal;
using Microsoft.EntityFrameworkCore.Update.Internal;
using PortableTextSearch.Internal;
using PortableTextSearch.Migrations.Operations;

namespace PortableTextSearch.Migrations;

/// <summary>
/// Extends the SQLite migration SQL generator to handle PortableTextSearch custom operations.
/// </summary>
internal sealed class PortableTextSearchMigrationsSqlGenerator(
    MigrationsSqlGeneratorDependencies dependencies,
    IRelationalAnnotationProvider relationalAnnotationProvider)
    : SqliteMigrationsSqlGenerator(dependencies, relationalAnnotationProvider)
{
    private const string RebuildTablePrefix = "ef_temp_";

    protected override void Generate(
        MigrationOperation operation,
        IModel? model,
        MigrationCommandListBuilder builder)
    {
        switch (operation)
        {
            case CreateSqliteTextSearchIndexOperation create:
                GenerateCreateSqliteTextSearchIndex(create, builder);
                break;
            case DropSqliteTextSearchIndexOperation drop:
                GenerateDropSqliteTextSearchIndex(drop, builder);
                break;
            // SQLite cannot alter most of a table in place, so EF implements such changes as a rebuild that ends
            // with this rename. The rebuild drops the original table, and with it the FTS synchronization triggers,
            // which are invisible to EF's model. Reinstall them here or the index silently stops being updated.
            case RenameTableOperation rename when rename.Name.StartsWith(RebuildTablePrefix, StringComparison.Ordinal)
                                                  && !string.IsNullOrEmpty(rename.NewName):
                base.Generate(operation, model, builder);
                GenerateRebuildTextSearchIndex(rename.NewName!, rename.NewSchema, model, builder);
                break;
            default:
                base.Generate(operation, model, builder);
                break;
        }
    }

    private static void GenerateCreateSqliteTextSearchIndex(
        CreateSqliteTextSearchIndexOperation operation,
        MigrationCommandListBuilder builder)
    {
        var definition = SqliteTextSearchMigrationDefinition.Create(
            operation.Table,
            operation.Columns,
            operation.VirtualTableName,
            operation.ContentKeyColumn);

        AppendCommands(definition.CreateStatements, builder);
    }

    private static void GenerateDropSqliteTextSearchIndex(
        DropSqliteTextSearchIndexOperation operation,
        MigrationCommandListBuilder builder)
    {
        var definition = SqliteTextSearchMigrationDefinition.Create(
            operation.Table,
            operation.Columns,
            operation.VirtualTableName,
            operation.ContentKeyColumn);

        AppendCommands(definition.DropStatements, builder);
    }

    private static void GenerateRebuildTextSearchIndex(
        string table,
        string? schema,
        IModel? model,
        MigrationCommandListBuilder builder)
    {
        var configurations = TextSearchConfigurationResolver.Resolve(model, ProviderNames.Sqlite);
        if (!configurations.TryGetValue(new TextSearchTableKey(table, schema), out var configuration)
            || configuration.KeyColumnName is null)
        {
            return;
        }

        var definition = SqliteTextSearchMigrationDefinition.Create(
            configuration.Table,
            configuration.SearchColumns,
            virtualTableName: null,
            configuration.KeyColumnName);

        AppendCommands(definition.CreateStatements, builder);
    }

    private static void AppendCommands(IReadOnlyList<string> statements, MigrationCommandListBuilder builder)
    {
        foreach (var statement in statements)
        {
            builder.AppendLine(statement);
            builder.EndCommand();
        }
    }
}

#pragma warning restore EF1001
