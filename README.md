# PortableTextSearch

PortableTextSearch is a small EF Core library that adds provider-neutral `EF.Functions.TextContains(...)` and `EF.Functions.TextContainsAny(...)` APIs for substring search on PostgreSQL and SQLite.

The repository now ships separate package lines for EF Core 8, 9, and 10. The public API stays the same across all three lines, but the package version must match the EF Core major version used by the consuming application.

It is designed to keep the application-facing LINQ the same while letting each provider translate to an efficient provider-specific strategy:

- PostgreSQL: `ILIKE` with `pg_trgm` indexes
- SQLite: FTS5 `MATCH` queries against a synchronized virtual table built with the trigram tokenizer

## Install and register

PortableTextSearch currently supports:

- package `8.x`: .NET 8, EF Core 8.x, Npgsql EF Core 8.x, SQLite EF Core 8.x
- package `9.x`: .NET 8, EF Core 9.x, Npgsql EF Core 9.x, SQLite EF Core 9.x
- package `10.x`: .NET 10, EF Core 10.x, Npgsql EF Core 10.x, SQLite EF Core 10.x

The package id is the same for all lines:

- `PortableTextSearch.EntityFrameworkCore`

Choose the package version that matches your EF Core major version.

Register PortableTextSearch on the same `DbContextOptionsBuilder` where the database provider is configured:

```csharp
optionsBuilder
    .UseNpgsql(connectionString)
    .UsePortableTextSearch();
```

The same registration works for SQLite:

```csharp
optionsBuilder
    .UseSqlite("Data Source=portable-text-search.db")
    .UsePortableTextSearch();
```

Example installation:

```bash
dotnet add package PortableTextSearch.EntityFrameworkCore --version 9.0.9-alpha.6
```

## Consuming app checklist

1. Install the package version matching your EF Core major version.
2. Register the provider and PortableTextSearch on the same `DbContextOptionsBuilder`.
3. Mark searchable string properties with `HasTextSearch(...)`.
4. Query with `EF.Functions.TextContains(...)` or `EF.Functions.TextContainsAny(...)`.
5. If you want helper-based scaffolded migrations, add the design-time shim in the startup project.
6. Scaffold and apply migrations as usual with `dotnet ef migrations add ...` and `dotnet ef database update`.

Minimal setup:

```csharp
optionsBuilder
    .UseSqlite(connectionString)
    .UsePortableTextSearch();
```

```csharp
protected override void OnModelCreating(ModelBuilder modelBuilder)
{
    modelBuilder.Entity<MessageRecipient>()
        .HasTextSearch(x => x.Email, x => x.Name);
}
```

If you want scaffolded migrations to call the PortableTextSearch helper methods instead of raw `migrationBuilder.Sql(...)`, add a small EF design-time shim to the startup project where you run `dotnet ef`:

```csharp
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.DependencyInjection;
using PortableTextSearch.Design;

internal sealed class DesignTimeServices : IDesignTimeServices
{
    public void ConfigureDesignTimeServices(IServiceCollection services)
    {
        new PortableTextSearchDesignTimeServices().ConfigureDesignTimeServices(services);
    }
}
```

## Configure searchable fields

Mark mapped string properties with `HasTextSearch(...)` in model configuration:

```csharp
protected override void OnModelCreating(ModelBuilder modelBuilder)
{
    modelBuilder.Entity<MessageRecipient>()
        .HasTextSearch(x => x.Email, x => x.Name);
}
```

The configuration is stored as EF Core model metadata. The expression must be a simple mapped string property access such as `x => x.Email`.

Types that share a table (table splitting) can each mark their own columns, such as a message's body kept on a type of
its own so that lists read without it. The table is indexed once with the columns of all of them, and
`TextContainsAny` can search across them:

```csharp
modelBuilder.Entity<Message>().HasTextSearch(x => x.Subject);
modelBuilder.Entity<MessageBody>().ToTable("Messages").HasTextSearch(x => x.Text);

context.Messages.Where(m => EF.Functions.TextContainsAny(term, m.Body.Text, m.Subject));
```

EF reads such a type through a LEFT JOIN of the table to itself on its primary key. PortableTextSearch removes such a
join from every query of a context that uses it and reads the columns from the row itself: each row matches only
itself, so the rows are the same. A search across the types is then one filter on one row, which PostgreSQL reads by
its trigram indexes (across the join it reads every row). Only a LEFT JOIN of a plain table to itself on exactly its
primary key is removed, whether EF or the query wrote it; an INNER JOIN, which can drop rows, and the target of an
`ExecuteUpdate` or `ExecuteDelete` are left as they are.

When `HasTextSearch(...)` is added or removed, EF Core migrations now pick that up automatically. PortableTextSearch contributes provider-specific SQL operations during model diffing so a newly scaffolded migration is not empty.

## Querying

Use the provider-neutral query API through `EF.Functions`:

```csharp
var recipients = await context.MessageRecipients
    .Where(x => EF.Functions.TextContains(x.Email, "alice"))
    .ToListAsync();
```

The value is searched for as given: one piece of text, found anywhere in the column, ignoring case. It is neither
trimmed nor split into words, and nothing in it is search syntax: spaces, quotes, punctuation and `%` or `_` are all
looked for as written. An empty or null value matches nothing. A constant and a parameter behave the same on both
providers.

A search for several words is several calls, joined as the caller wants them:

```csharp
// The phrase
.Where(x => EF.Functions.TextContains(x.Name, "john smith"))

// Both words, anywhere
.Where(x => EF.Functions.TextContains(x.Name, "john") && EF.Functions.TextContains(x.Name, "smith"))

// Either word
.Where(x => EF.Functions.TextContains(x.Name, "john") || EF.Functions.TextContains(x.Name, "smith"))
```

Each call stays one index-backed predicate, so composing them keeps the indexes in use.

For multi-field search, you can either compose ordinary LINQ:

```csharp
var recipients = await context.MessageRecipients
    .Where(x =>
        EF.Functions.TextContains(x.Email, "alice") ||
        EF.Functions.TextContains(x.Name, "alice"))
    .ToListAsync();
```

Or use `TextContainsAny(...)` for 2-32 fields:

```csharp
var recipients = await context.MessageRecipients
    .Where(x => EF.Functions.TextContainsAny("alice", x.Email, x.Name))
    .ToListAsync();
```

```csharp
var recipients = await context.MessageRecipients
    .Where(x => EF.Functions.TextContainsAny(
        "alice",
        x.Email,
        x.Name,
        x.AddressLine1,
        x.AddressLine2,
        x.CompanyName,
        x.Notes))
    .ToListAsync();
```

`TextContains` and `TextContainsAny` are intended only for EF-translated LINQ. They throw if evaluated client-side.

## Provider behavior

### PostgreSQL

`TextContains(field, value)` translates to one `ILIKE`, with `%`, `_` and the escape character `!` in the value
escaped so they are searched as themselves; a parameter is escaped in SQL as the query runs, and an empty one is ruled
out beside it:

```sql
field ILIKE format('%%%s%%', escaped value) ESCAPE '!'
```

This is intended to pair with `pg_trgm` GIN indexes.

Migration helpers:

```csharp
protected override void Up(MigrationBuilder migrationBuilder)
{
    migrationBuilder.EnsurePostgresTrigramExtension();

    migrationBuilder.CreatePostgresTextSearchIndex(
        table: "MessageRecipients",
        column: "Email");

    migrationBuilder.CreatePostgresTextSearchIndex(
        table: "MessageRecipients",
        column: "Name");
}
```

When a migration is scaffolded from `HasTextSearch(...)`, PortableTextSearch can emit the equivalent helper-method calls automatically when the design-time shim above is present. The helpers below remain available if you prefer to write or customize the migration by hand.

These helpers emit SQL for:

- `CREATE EXTENSION IF NOT EXISTS pg_trgm;`
- `CREATE INDEX ... USING GIN (... gin_trgm_ops);`

### SQLite

`TextContains(field, value)` translates to an FTS5-backed `MATCH` query against a synchronized virtual table created by the SQLite migration helper.
The table uses FTS5's `trigram` tokenizer (SQLite 3.34 or later), so a value is found anywhere in a column, within words, ignoring case,
as on PostgreSQL: `invoice` finds `Invoices for March`, and `exam` finds `bob@example.com`.
The SQLite implementation supports single-column integer and Guid keys by storing the real entity key in an unindexed FTS column rather than relying on the FTS table's internal `rowid`.

PortableTextSearch compiles SQLite `MATCH` input itself instead of passing raw user text through to FTS5 query syntax:
the whole value is quoted as one phrase, its quotes doubled; a constant when the query is translated, a parameter's when
the query runs. This prevents plain user input such as `query-1774300743237-8a756b7e` from leaking into SQLite FTS parser syntax.

A trigram index finds nothing for a value shorter than three characters, so such a value becomes a `LIKE` on the virtual
table instead, its `%` and `_` escaped, which SQLite answers by reading every row. Its case is ignored for ASCII letters
only, as SQLite's `LIKE` does.

Tables built by an earlier version used SQLite's default `unicode61` tokenizer, which finds whole words only. The model
now records the tokenizer (`PortableTextSearch:SqliteTokenizer`), so the next `dotnet ef migrations add` drops and
rebuilds those tables, refilling them from their base tables.

Migration helpers:

```csharp
protected override void Up(MigrationBuilder migrationBuilder)
{
    migrationBuilder.CreateTable(
        name: "MessageRecipients",
        columns: table => new
        {
            Id = table.Column<int>(type: "INTEGER", nullable: false),
            Email = table.Column<string>(type: "TEXT", maxLength: 256, nullable: true),
            Name = table.Column<string>(type: "TEXT", maxLength: 256, nullable: true)
        },
        constraints: table => table.PrimaryKey("PK_MessageRecipients", x => x.Id));

    migrationBuilder.CreateSqliteTextSearchIndex(
        table: "MessageRecipients",
        columns: ["Email", "Name"],
        contentRowIdColumn: "Id");
}
```

When a migration is scaffolded from `HasTextSearch(...)`, PortableTextSearch can emit the equivalent helper-method calls automatically when the design-time shim above is present. The helper remains available if you want to author the migration explicitly.

The helper creates:

- the FTS5 virtual table
- an unindexed key column used to link FTS matches back to the base table
- a seed statement for existing rows
- insert, update, and delete synchronization triggers

The helper is idempotent: it drops any existing FTS table and triggers for the base table first, so it can be re-run against a partially existing index.

### Table rebuilds

SQLite implements most schema changes (altering a foreign key, changing a column type or nullability, dropping a column) as a table rebuild, which drops the base table and with it the FTS synchronization triggers. PortableTextSearch detects the rebuild during SQL generation and reinstalls the FTS table, its contents and its triggers automatically, so no action is needed in scaffolded migrations.

Databases migrated with version `10.0.0-alpha.10` or earlier may already have lost their triggers: search then returns only rows written before the rebuild. To repair one, add a migration that re-runs the helper:

```csharp
protected override void Up(MigrationBuilder migrationBuilder)
    => migrationBuilder.CreateSqliteTextSearchIndex(
        table: "MessageRecipients",
        columns: ["Email", "Name"],
        contentRowIdColumn: "Id");
```

To find affected tables, every row of this query must report 3:

```sql
SELECT tbl_name, (SELECT COUNT(*) FROM sqlite_master t
                  WHERE t.type = 'trigger' AND t.tbl_name = f.base) AS triggers
FROM (SELECT replace(name, '_TextSearch', '') AS base FROM sqlite_master
      WHERE type = 'table' AND name LIKE '%\_TextSearch' ESCAPE '\') f;
```

Current SQLite caveats:

- query translation assumes the default virtual table naming convention used by `CreateSqliteTextSearchIndex(...)`
- custom SQLite virtual table names are supported by the migration helper, but query translation is not yet model-configurable for custom names
- SQLite text search currently requires a single-column primary key; composite keys are supported for PostgreSQL but not for the SQLite FTS path
- when multiple entities share the same column name with `HasTextSearch` (e.g. both `ContactAddress` and `MessageRecipient` have an `Email` column), the SQLite FTS translator uses table metadata from the `ColumnExpression` to resolve the correct FTS table. On EF Core 8 and 10+ this is definitive. On EF Core 9, the `ColumnExpression` does not expose table metadata, so the translator falls back to disambiguating by matching all column names from a `TextContainsAny` call against entity configurations. This works reliably unless two distinct entities have the exact same set of text-search columns

## Tests

The solution includes:

- model-configuration tests
- SQL translation tests for PostgreSQL and SQLite
- migration helper tests
- end-to-end SQLite workflow tests against a real in-memory SQLite database
- end-to-end PostgreSQL workflow and performance tests against a real local PostgreSQL server
- performance smoke tests comparing `TextContains(...)` with a naive `Contains(...)` query

This repo now carries parallel test projects for all supported EF Core majors:

- `PortableTextSearch.Tests` validates the EF Core 8 package line
- `PortableTextSearch.Tests.EF9` validates the EF Core 9 package line
- `PortableTextSearch.Tests.EF10` validates the EF Core 10 package line

### PostgreSQL local test setup

PostgreSQL integration and performance tests are opt-in. They look for either:

- `PortableTextSearch.Tests/postgres.local.json`
- environment overrides

Start from `PortableTextSearch.Tests/postgres.local.json.example`:

```json
{
  "AdminConnectionString": "Host=localhost;Database=postgres;Username=test;Password=test",
  "DatabaseNamePrefix": "portable_text_search_tests"
}
```

The configured account must be able to:

- connect to the maintenance database
- create and drop databases
- create the `pg_trgm` extension inside the temporary test database

Each PostgreSQL integration test run creates a fresh temporary database, applies migrations, runs the test workflow, and drops the database during teardown.

Environment overrides are also supported:

- `PORTABLE_TEXT_SEARCH_POSTGRES_ADMIN_CONNECTION`
- `PORTABLE_TEXT_SEARCH_POSTGRES_DATABASE_NAME`

## EF version differences

The package lines share the same public API and the same behavior goals. The main differences between EF Core 8, 9, and 10 support are internal:

- EF8 uses older internal constructor and SQL-processor signatures in the SQLite query pipeline.
- EF9 and EF10 use newer `SelectExpression` and relational SQL-processor shapes.
- EF10 requires a different relational parameter-based SQL processor entry point than EF8/EF9.

That version-specific code is isolated to the provider-integration layer. The public APIs, migration helpers, and test coverage stay aligned across all three package lines.
