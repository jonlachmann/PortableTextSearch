using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using PortableTextSearch;
using PortableTextSearch.Functions;
using PortableTextSearch.Query;
using PortableTextSearch.Tests.TestModel;

namespace PortableTextSearch.Tests;

public sealed class PostgreSqlQueryTranslationTests
{
    [Fact]
    public void TextContains_translates_to_ilike_pattern()
    {
        using var context = CreateContext();

        var sql = context.MessageRecipients
            .Where(x => EF.Functions.TextContains(x.Email, "alice"))
            .ToQueryString();

        sql.Should().Contain("ILIKE");
        sql.Should().Contain("%");
        sql.Should().Contain("\"Email\"");
    }

    [Fact]
    public void TextContains_searches_the_value_as_given()
    {
        using var context = CreateContext();
        var parameter = "alice bob";

        var constantSql = context.MessageRecipients
            .Where(x => EF.Functions.TextContains(x.Email, "alice bob"))
            .ToQueryString();
        var parameterSql = context.MessageRecipients
            .Where(x => EF.Functions.TextContains(x.Email, parameter))
            .ToQueryString();

        constantSql.Should().Contain("ILIKE").And.Contain("alice bob").And.NotContain(" OR ");
        parameterSql.Should().Contain("ILIKE").And.Contain("alice bob").And.NotContain(" OR ");
    }

    [Fact]
    public void TextContains_searches_wildcards_as_themselves()
    {
        using var context = CreateContext();
        var parameter = "50%_off";

        var constantSql = context.MessageRecipients
            .Where(x => EF.Functions.TextContains(x.Email, "50%_off"))
            .ToQueryString();
        var parameterSql = context.MessageRecipients
            .Where(x => EF.Functions.TextContains(x.Email, parameter))
            .ToQueryString();

        constantSql.Should().Contain("50!%!_off").And.Contain("ESCAPE '!'");
        parameterSql.Should().Contain("replace(");
    }

    [Fact]
    public void TextContains_empty_input_short_circuits()
    {
        using var context = CreateContext();

        var sql = context.MessageRecipients
            .Where(x => EF.Functions.TextContains(x.Email, ""))
            .ToQueryString();

        sql.Should().Contain("FALSE");
        sql.Should().NotContain("ILIKE");
    }

    [Fact]
    public void TextContains_can_be_composed_with_or_conditions()
    {
        using var context = CreateContext();

        var sql = context.MessageRecipients
            .Where(x =>
                EF.Functions.TextContains(x.Email, "alice") ||
                EF.Functions.TextContains(x.Name, "alice"))
            .ToQueryString();

        sql.Should().Contain("ILIKE");
        sql.Should().Contain(" OR ");
        sql.Should().Contain("\"Email\"");
        sql.Should().Contain("\"Name\"");
    }

    [Fact]
    public void TextContainsAny_translates_to_or_conditions()
    {
        using var context = CreateContext();

        var sql = context.MessageRecipients
            .Where(x => EF.Functions.TextContainsAny("alice", x.Email, x.Name))
            .ToQueryString();

        sql.Should().Contain("ILIKE");
        sql.Should().Contain(" OR ");
        sql.Should().Contain("\"Email\"");
        sql.Should().Contain("\"Name\"");
    }

    [Fact]
    public void TextContainsAny_supports_thirty_two_fields()
    {
        using var context = CreateContext();

        var sql = context.MessageRecipients
            .Where(x => EF.Functions.TextContainsAny(
                "alice",
                x.Email,
                x.Name,
                x.Email,
                x.Name,
                x.Email,
                x.Name,
                x.Email,
                x.Name,
                x.Email,
                x.Name,
                x.Email,
                x.Name,
                x.Email,
                x.Name,
                x.Email,
                x.Name,
                x.Email,
                x.Name,
                x.Email,
                x.Name,
                x.Email,
                x.Name,
                x.Email,
                x.Name,
                x.Email,
                x.Name,
                x.Email,
                x.Name,
                x.Email,
                x.Name,
                x.Email,
                x.Name))
            .ToQueryString();

        sql.Should().Contain("ILIKE");
        sql.Should().Contain(" OR ");
        sql.Should().Contain("\"Email\"");
        sql.Should().Contain("\"Name\"");
    }

    [Fact]
    public void TextContains_can_be_nested_with_other_predicates()
    {
        using var context = CreateContext();

        var sql = context.MessageRecipients
            .Where(x => x.Type == 1 && EF.Functions.TextContains(x.Email, "alice"))
            .ToQueryString();

        sql.Should().Contain("WHERE");
        sql.Should().Contain("\"Type\" = 1");
        sql.Should().Contain("ILIKE");
    }

    [Fact]
    public void TextContains_parameterized_uses_format_not_concatenation()
    {
        using var context = CreateContext();

        var searchTerm = "alice";
        var sql = context.MessageRecipients
            .Where(x => EF.Functions.TextContains(x.Email, searchTerm))
            .ToQueryString();

        sql.Should().Contain("ILIKE");
        sql.Should().Contain("format(");
        sql.Should().NotContain("|| '%'", "concatenation prevents GIN trigram index usage");
    }

    [Fact]
    public void TextContains_null_input_matches_nothing()
    {
        using var context = CreateContext();

        var sql = context.MessageRecipients
            .Where(x => EF.Functions.TextContains(x.Email, null))
            .ToQueryString();

        sql.Should().Contain("FALSE");
        sql.Should().NotContain("client");
    }

    private static PortableTextSearchTestContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<PortableTextSearchTestContext>()
            .UseNpgsql("Host=localhost;Database=portable_text_search_tests;Username=test;Password=test")
            .UsePortableTextSearch()
            .Options;

        return new PortableTextSearchTestContext(options);
    }
}
