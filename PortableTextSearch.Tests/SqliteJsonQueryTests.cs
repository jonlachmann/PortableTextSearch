using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using PortableTextSearch.Query;

namespace PortableTextSearch.Tests;

/// The generator replaced for MATCH must keep what SQLite's own generator does, such as reading into a JSON column.
public sealed class SqliteJsonQueryTests
{
    [Fact]
    public void A_query_into_a_json_column_runs()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        var options = new DbContextOptionsBuilder<JsonContext>().UseSqlite(connection).UsePortableTextSearch().Options;
        using var context = new JsonContext(options);
        context.Database.EnsureCreated();
        context.Notes.Add(new Note { Tags = [new Tag { Key = "red", Label = "Red" }] });
        context.Notes.Add(new Note { Tags = [new Tag { Key = "blue", Label = "Blue" }] });
        context.SaveChanges();

        var labels = context.Notes.Where(n => n.Tags.Any(t => t.Key == "red")).Select(n => n.Tags.First().Label).ToList();

        labels.Should().Equal("Red");
    }

    public sealed class Note
    {
        public int Id { get; set; }
        public List<Tag> Tags { get; set; } = [];
    }

    public sealed class Tag
    {
        public string Key { get; set; } = "";
        public string Label { get; set; } = "";
    }

    public sealed class JsonContext(DbContextOptions<JsonContext> options) : DbContext(options)
    {
        public DbSet<Note> Notes => Set<Note>();

        protected override void OnModelCreating(ModelBuilder modelBuilder) =>
            modelBuilder.Entity<Note>().OwnsMany(n => n.Tags, tags => tags.ToJson());
    }
}
