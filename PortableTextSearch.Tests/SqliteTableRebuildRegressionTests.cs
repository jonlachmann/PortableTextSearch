using System.ComponentModel.DataAnnotations;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using PortableTextSearch.Configuration;
using PortableTextSearch.Functions;
using PortableTextSearch.Migrations;
using PortableTextSearch.Query;

namespace PortableTextSearch.Tests;

/// <summary>
/// SQLite implements most schema changes as a table rebuild, which drops the FTS synchronization triggers.
/// The generator has to reinstall and backfill them, otherwise the index silently freezes.
/// </summary>
public sealed class SqliteTableRebuildRegressionTests
{
    [Fact]
    public async Task Table_rebuild_keeps_text_search_working_for_old_and_new_rows()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();

        var options = new DbContextOptionsBuilder<RebuildContext>()
            .UseSqlite(connection, sqlite => sqlite.MigrationsAssembly(typeof(RebuildContext).Assembly.FullName))
            .UsePortableTextSearch()
            .Options;

        await using (var context = new RebuildContext(options))
        {
            await context.GetService<IMigrator>().MigrateAsync("20260914000100_CreateRebuildSchema");
            context.Messages.Add(new RebuildMessage { Id = 1, Subject = "quarterly report" });
            await context.SaveChangesAsync();
        }

        await using (var context = new RebuildContext(options))
        {
            await context.Database.MigrateAsync();
        }

        await using (var context = new RebuildContext(options))
        {
            context.Messages.Add(new RebuildMessage { Id = 2, Subject = "annual report" });
            await context.SaveChangesAsync();
        }

        await using (var context = new RebuildContext(options))
        {
            var triggers = await CountTriggersAsync(connection, "RebuildMessages");
            triggers.Should().Be(3, "the rebuild must not leave the FTS table without its synchronization triggers");

            var matches = await context.Messages
                .Where(x => EF.Functions.TextContains(x.Subject, "report"))
                .OrderBy(x => x.Id)
                .ToListAsync();

            matches.Select(x => x.Id).Should().Equal(1, 2);
        }
    }

    private static async Task<long> CountTriggersAsync(SqliteConnection connection, string table)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'trigger' AND tbl_name = $table;";
        command.Parameters.AddWithValue("$table", table);
        return (long)(await command.ExecuteScalarAsync())!;
    }

    public sealed class RebuildContext(DbContextOptions<RebuildContext> options) : DbContext(options)
    {
        public DbSet<RebuildMessage> Messages => Set<RebuildMessage>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => ConfigureModel(modelBuilder, subjectMaxLength: 512);

        public static void ConfigureModel(ModelBuilder modelBuilder, int subjectMaxLength)
            => modelBuilder.Entity<RebuildMessage>(builder =>
            {
                builder.ToTable("RebuildMessages");
                builder.HasKey(x => x.Id);
                builder.Property(x => x.Subject).HasMaxLength(subjectMaxLength);
                builder.HasTextSearch(x => x.Subject);
            });
    }

    public sealed class RebuildMessage
    {
        public int Id { get; init; }

        [MaxLength(512)]
        public string? Subject { get; set; }
    }

    [DbContext(typeof(RebuildContext))]
    [Migration("20260914000100_CreateRebuildSchema")]
    public sealed class CreateRebuildSchemaMigration : Migration
    {
        protected override void BuildTargetModel(ModelBuilder modelBuilder)
            => RebuildContext.ConfigureModel(modelBuilder, subjectMaxLength: 256);

        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "RebuildMessages",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", false),
                    Subject = table.Column<string>(type: "TEXT", maxLength: 256, nullable: true)
                },
                constraints: table => table.PrimaryKey("PK_RebuildMessages", x => x.Id));

            migrationBuilder.CreateSqliteTextSearchIndex(
                table: "RebuildMessages",
                columns: ["Subject"],
                contentRowIdColumn: "Id");
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropSqliteTextSearchIndex(
                table: "RebuildMessages",
                columns: ["Subject"],
                contentRowIdColumn: "Id");

            migrationBuilder.DropTable("RebuildMessages");
        }
    }

    /// <summary>Widening a column is not an in-place change in SQLite, so EF rebuilds the whole table.</summary>
    [DbContext(typeof(RebuildContext))]
    [Migration("20260914000200_WidenSubject")]
    public sealed class WidenSubjectMigration : Migration
    {
        protected override void BuildTargetModel(ModelBuilder modelBuilder)
            => RebuildContext.ConfigureModel(modelBuilder, subjectMaxLength: 512);

        protected override void Up(MigrationBuilder migrationBuilder)
            => migrationBuilder.AlterColumn<string>(
                name: "Subject",
                table: "RebuildMessages",
                type: "TEXT",
                maxLength: 512,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "TEXT",
                oldMaxLength: 256,
                oldNullable: true);

        protected override void Down(MigrationBuilder migrationBuilder)
            => migrationBuilder.AlterColumn<string>(
                name: "Subject",
                table: "RebuildMessages",
                type: "TEXT",
                maxLength: 256,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "TEXT",
                oldMaxLength: 512,
                oldNullable: true);
    }
}
