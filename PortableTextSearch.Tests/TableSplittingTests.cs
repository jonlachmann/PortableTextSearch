using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using PortableTextSearch.Configuration;
using PortableTextSearch.Functions;
using PortableTextSearch.Migrations.Operations;
using PortableTextSearch.Query;

namespace PortableTextSearch.Tests;

/// <summary>
/// A searchable column can belong to a type that shares its table with another (table splitting), as a message's body
/// kept apart from its headers so that a list reads without it. The table is indexed once with the columns of both,
/// and a search across them translates.
/// </summary>
public sealed class TableSplittingTests
{
    [Fact]
    public void Sqlite_model_diff_indexes_the_table_once_with_the_columns_of_both_types()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        using var context = CreateSqliteContext(connection);

        var operations = GetCreateOperations(context);

        var create = operations.OfType<CreateSqliteTextSearchIndexOperation>().Single();
        create.Table.Should().Be("SplitMessages");
        create.Columns.Should().Equal("Subject", "Text");
        create.ContentKeyColumn.Should().Be("Id");
    }

    [Fact]
    public void Postgres_model_diff_indexes_the_columns_of_both_types()
    {
        using var context = CreatePostgresContext();

        var operations = GetCreateOperations(context);

        operations.OfType<CreatePostgresTextSearchIndexOperation>()
            .Select(operation => (operation.Table, operation.Column))
            .Should()
            .Equal(("SplitMessages", "Subject"), ("SplitMessages", "Text"));
    }

    [Fact]
    public async Task Sqlite_search_finds_by_the_column_of_either_type()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var context = CreateSqliteContext(connection);
        Execute(context, GetCreateOperations(context));
        context.Messages.AddRange(
            new SplitMessage { Subject = "quarterly report", Body = new SplitMessageBody { Text = "numbers attached" } },
            new SplitMessage { Subject = "lunch", Body = new SplitMessageBody { Text = "the report is late" } },
            new SplitMessage { Subject = "hello", Body = new SplitMessageBody { Text = "nothing here" } });
        await context.SaveChangesAsync();

        var inEither = await context.Messages
            .Where(m => EF.Functions.TextContainsAny("report", m.Body.Text, m.Subject))
            .Select(m => m.Subject)
            .OrderBy(subject => subject)
            .ToListAsync();
        var inBody = await context.Messages
            .Where(m => EF.Functions.TextContains(m.Body.Text, "late"))
            .Select(m => m.Subject)
            .ToListAsync();

        inEither.Should().Equal("lunch", "quarterly report");
        inBody.Should().Equal("lunch");
    }

    [Fact]
    public void Sqlite_reads_the_other_type_from_the_same_row_without_joining_the_table_to_itself()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        using var context = CreateSqliteContext(connection);

        var filtered = context.Messages.Where(m => m.Body.Text == "x" || m.Subject == "y").Select(m => m.Id).ToQueryString();
        var included = context.Messages.Include(m => m.Body).ToQueryString();

        filtered.Should().NotContain("JOIN");
        included.Should().NotContain("JOIN");
    }

    [Fact]
    public void Postgres_search_across_both_types_reads_one_row()
    {
        using var context = CreatePostgresContext();

        var sql = context.Messages
            .Where(m => EF.Functions.TextContainsAny("report", m.Body.Text, m.Subject))
            .ToQueryString();

        sql.Should().NotContain("JOIN").And.Contain("s.\"Text\" ILIKE").And.Contain("s.\"Subject\" ILIKE");
    }

    [Fact]
    public async Task Sqlite_includes_the_other_type_from_the_same_row()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var context = CreateSqliteContext(connection);
        Execute(context, GetCreateOperations(context));
        context.Messages.Add(new SplitMessage { Subject = "hello", Body = new SplitMessageBody { Text = "the body" } });
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var message = await context.Messages.AsNoTracking().Include(m => m.Body).SingleAsync();
        var listed = await context.Messages.AsNoTracking().SingleAsync();

        message.Body.Text.Should().Be("the body");
        listed.Body.Should().BeNull("a read that doesn't include the body leaves it out");
    }

    [Fact]
    public async Task Sqlite_reads_the_other_type_of_a_joined_table_from_its_row()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var context = CreateSqliteContext(connection);
        Execute(context, GetCreateOperations(context));
        context.Replies.Add(new SplitReply { Message = new SplitMessage { Subject = "hello", Body = new SplitMessageBody { Text = "the body" } } });
        await context.SaveChangesAsync();

        var query = context.Replies.Select(r => r.Message.Body.Text);

        query.ToQueryString().Split("JOIN").Should().HaveCount(2, "the reply joins its message, which reads its body from its own row");
        (await query.SingleAsync()).Should().Be("the body");
    }

    [Fact]
    public async Task An_inner_join_of_the_table_to_itself_still_drops_the_rows_without_one()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var context = CreateSqliteContext(connection);
        Execute(context, GetCreateOperations(context));
        context.Messages.Add(new SplitMessage { Subject = "alone", Body = new SplitMessageBody() });
        context.Replies.Add(new SplitReply { Message = new SplitMessage { Subject = "replied", Body = new SplitMessageBody() } });
        await context.SaveChangesAsync();

        // The reply, possibly none, joined again to itself on its key: only the messages with one stay
        var subjects = await (
                from message in context.Messages
                join reply in context.Replies on message.Id equals reply.MessageId into replies
                from reply in replies.DefaultIfEmpty()
                join same in context.Replies on reply!.Id equals same.Id
                select message.Subject)
            .ToListAsync();

        subjects.Should().Equal("replied");
    }

    [Fact]
    public async Task An_update_of_the_other_type_runs()
    {
        // EF 8 doesn't translate an update of a type that shares its table
        if (typeof(DbContext).Assembly.GetName().Version!.Major < 9)
        {
            return;
        }

        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var context = CreateSqliteContext(connection);
        Execute(context, GetCreateOperations(context));
        context.Messages.Add(new SplitMessage { Subject = "a", Body = new SplitMessageBody { Text = "old" } });
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        await context.Messages.Where(m => m.Subject == "a").Select(m => m.Body).ExecuteUpdateAsync(b => b.SetProperty(x => x.Text, "new"));

        (await context.Messages.Select(m => m.Body.Text).SingleAsync()).Should().Be("new");
    }

    [Fact]
    public void A_join_of_the_table_to_itself_on_its_key_and_more_stays()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        using var context = CreateSqliteContext(connection);

        var sql = (
                from a in context.Messages
                join b in context.Messages on new { a.Id, a.Subject } equals new { b.Id, Subject = "x" } into matches
                from b in matches.DefaultIfEmpty()
                select new { a.Id, Other = b!.Subject })
            .ToQueryString();

        sql.Should().Contain("JOIN");
    }

    [Fact]
    public void A_join_of_the_table_to_itself_on_another_column_stays()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        using var context = CreateSqliteContext(connection);

        var sql = context.Messages
            .Join(context.Messages, a => a.Subject, b => b.Subject, (a, b) => new { A = a.Id, B = b.Id })
            .ToQueryString();

        sql.Should().Contain("JOIN");
    }

    private static IReadOnlyList<MigrationOperation> GetCreateOperations(DbContext context)
        => context.GetService<IMigrationsModelDiffer>()
            .GetDifferences(null, context.GetService<IDesignTimeModel>().Model.GetRelationalModel());

    private static void Execute(DbContext context, IReadOnlyList<MigrationOperation> operations)
    {
        var connection = context.Database.GetDbConnection();
        foreach (var migrationCommand in context.GetService<IMigrationsSqlGenerator>().Generate(operations, context.Model))
        {
            using var command = connection.CreateCommand();
            command.CommandText = migrationCommand.CommandText;
            command.ExecuteNonQuery();
        }
    }

    private static SplitContext CreateSqliteContext(SqliteConnection connection)
        => new(new DbContextOptionsBuilder<SplitContext>().UseSqlite(connection).UsePortableTextSearch().Options);

    private static SplitContext CreatePostgresContext()
        => new(new DbContextOptionsBuilder<SplitContext>()
            .UseNpgsql("Host=localhost;Database=portable_text_search;Username=test;Password=test")
            .UsePortableTextSearch()
            .Options);

    public sealed class SplitMessage
    {
        public int Id { get; set; }
        public string Subject { get; set; } = "";
        public SplitMessageBody Body { get; set; } = null!;
    }

    public sealed class SplitMessageBody
    {
        public int Id { get; set; }
        public string Text { get; set; } = "";
    }

    public sealed class SplitReply
    {
        public int Id { get; set; }
        public int MessageId { get; set; }
        public SplitMessage Message { get; set; } = null!;
    }

    public sealed class SplitContext(DbContextOptions<SplitContext> options) : DbContext(options)
    {
        public DbSet<SplitMessage> Messages => Set<SplitMessage>();
        public DbSet<SplitReply> Replies => Set<SplitReply>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<SplitMessage>(builder =>
            {
                builder.ToTable("SplitMessages");
                builder.HasOne(m => m.Body).WithOne().HasForeignKey<SplitMessageBody>(body => body.Id);
                builder.Navigation(m => m.Body).IsRequired();
                builder.HasTextSearch(m => m.Subject);
            });
            modelBuilder.Entity<SplitMessageBody>(builder =>
            {
                builder.ToTable("SplitMessages");
                builder.HasTextSearch(body => body.Text);
            });
        }
    }
}
