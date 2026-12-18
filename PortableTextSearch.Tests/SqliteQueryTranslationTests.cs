using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using PortableTextSearch;
using PortableTextSearch.Functions;
using PortableTextSearch.Query;
using PortableTextSearch.Tests.TestModel;

namespace PortableTextSearch.Tests;

public sealed class SqliteQueryTranslationTests
{
    [Fact]
    public void TextContains_translates_to_fts_key_subquery()
    {
        using var context = CreateContext();

        var sql = context.MessageRecipients
            .Where(x => EF.Functions.TextContains(x.Email, "alice"))
            .ToQueryString();

        sql.Should().Contain(" IN (");
        sql.Should().Contain("SELECT \"__pts_entity_key\", \"Email\", \"Name\" FROM \"MessageRecipients_TextSearch\"");
        sql.Should().Contain("\"Email\" MATCH '\"alice\"'");
    }

    /// A value shorter than a trigram, which SQLite's trigram index finds nothing for, is a LIKE on the table, its wildcards
    /// escaped; a constant compiled once, as a query of constants is cached processed.
    [Fact]
    public void A_value_shorter_than_a_trigram_is_a_like_with_its_wildcards_escaped()
    {
        using var context = CreateContext();

        var sql = context.MessageRecipients
            .Where(x => EF.Functions.TextContains(x.Email, "%_"))
            .ToQueryString();

        sql.Should().Contain("\"Email\" LIKE '%!%!_%' ESCAPE '!'");
        sql.Should().NotContain("MATCH");
    }

    [Fact]
    public void A_parameter_shorter_than_a_trigram_is_a_like_and_a_longer_one_a_phrase()
    {
        using var context = CreateContext();
        var shortValue = "ab";
        var longValue = "abc";

        context.MessageRecipients.Where(x => EF.Functions.TextContains(x.Email, shortValue)).ToQueryString()
            .Should().Contain("\"Email\" LIKE '%ab%' ESCAPE '!'");
        context.MessageRecipients.Where(x => EF.Functions.TextContains(x.Email, longValue)).ToQueryString()
            .Should().Contain("\"Email\" MATCH '\"abc\"'");
    }

    [Fact]
    public void TextContains_can_be_composed_with_and_or_logic()
    {
        using var context = CreateContext();

        var sql = context.MessageRecipients
            .Where(x =>
                x.Type == 2 &&
                (EF.Functions.TextContains(x.Email, "alice") || EF.Functions.TextContains(x.Name, "alice")))
            .ToQueryString();

        sql.Should().Contain("\"Email\" MATCH '\"alice\"'");
        sql.Should().Contain("\"Name\" MATCH '\"alice\"'");
        sql.Should().Contain(" OR ");
        sql.Should().Contain("\"Type\" = 2");
    }

    [Fact]
    public void Two_searches_of_one_column_for_different_values_both_stay()
    {
        using var context = CreateContext();

        var sql = context.MessageRecipients
            .Where(x => EF.Functions.TextContains(x.Email, "alice") || EF.Functions.TextContains(x.Email, "bob"))
            .ToQueryString();

        sql.Should().Contain("\"Email\" MATCH '\"alice\"'");
        sql.Should().Contain("\"Email\" MATCH '\"bob\"'");
    }

    [Fact]
    public void Two_searches_of_the_same_columns_for_different_parameters_both_stay()
    {
        using var context = CreateContext();
        var first = "alice";
        var second = "bob";

        var sql = context.MessageRecipients
            .Where(x => EF.Functions.TextContainsAny(first, x.Email, x.Name) || EF.Functions.TextContainsAny(second, x.Email, x.Name))
            .ToQueryString();

        sql.Should().Contain("\"Email\" MATCH '\"alice\"'");
        sql.Should().Contain("\"Email\" MATCH '\"bob\"'");
        sql.Should().Contain("\"Name\" MATCH '\"bob\"'");
    }

    [Fact]
    public void TextContainsAny_translates_to_an_or_of_fts_searches()
    {
        using var context = CreateContext();

        var sql = context.MessageRecipients
            .Where(x => EF.Functions.TextContainsAny("alice", x.Email, x.Name))
            .ToQueryString();

        sql.Should().Contain("\"Email\" MATCH '\"alice\"'");
        sql.Should().Contain("\"Name\" MATCH '\"alice\"'");
        sql.Should().Contain(" OR ");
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

        sql.Should().Contain("\"Email\" MATCH '\"alice\"'");
        sql.Should().Contain("\"Name\" MATCH '\"alice\"'");
        sql.Should().Contain(" OR ");
    }

    [Fact]
    public void TextContains_remains_server_translatable()
    {
        var action = () =>
        {
            using var context = CreateContext();
            _ = context.MessageRecipients
                .Where(x => EF.Functions.TextContains(x.Email, "alice"))
                .ToQueryString();
        };

        action.Should().NotThrow();
    }

    [Fact]
    public void TextContains_searches_the_value_as_given()
    {
        using var context = CreateContext();
        var parameter = "draft query-1774300743237-8a756b7e";

        var constantSql = context.MessageRecipients
            .Where(x => EF.Functions.TextContains(x.Email, "draft query-1774300743237-8a756b7e"))
            .ToQueryString();
        var parameterSql = context.MessageRecipients
            .Where(x => EF.Functions.TextContains(x.Email, parameter))
            .ToQueryString();

        constantSql.Should().Contain("\"Email\" MATCH '\"draft query-1774300743237-8a756b7e\"'");
        parameterSql.Should().Contain("\"Email\" MATCH '\"draft query-1774300743237-8a756b7e\"'");
    }

    [Fact]
    public void TextContains_escapes_embedded_quotes_for_sqlite_fts()
    {
        using var context = CreateContext();

        var sql = context.MessageRecipients
            .Where(x => EF.Functions.TextContains(x.Email, "say \"hello\""))
            .ToQueryString();

        sql.Should().Contain("\"Email\" MATCH '\"say \"\"hello\"\"\"'");
    }

    [Fact]
    public void TextContains_treats_punctuation_inside_terms_as_data()
    {
        using var context = CreateContext();

        var sql = context.MessageRecipients
            .Where(x => EF.Functions.TextContains(x.Email, "alpha, beta"))
            .ToQueryString();

        sql.Should().Contain("\"Email\" MATCH '\"alpha, beta\"'");
    }

    [Fact]
    public void TextContains_empty_input_short_circuits_without_match()
    {
        using var context = CreateContext();

        var sql = context.MessageRecipients
            .Where(x => EF.Functions.TextContains(x.Email, ""))
            .ToQueryString();

        sql.Should().NotContain(" MATCH ");
    }

    private static PortableTextSearchTestContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<PortableTextSearchTestContext>()
            .UseSqlite("Data Source=portable-text-search-tests.db")
            .UsePortableTextSearch()
            .Options;

        return new PortableTextSearchTestContext(options);
    }
}
