namespace PortableTextSearch.Internal;

/// <summary>Reads a search value as the one piece of text it is: neither trimmed nor split. Null and empty search for
/// nothing.</summary>
internal static class TextSearchPatternCompiler
{
    public static TextSearchInput Parse(string? value)
    {
        if (value is null)
        {
            return TextSearchInput.Null;
        }

        return value.Length == 0 ? TextSearchInput.Empty : new TextSearchInput(false, false, value);
    }

    /// <summary>The shortest value SQLite's trigram index finds; a shorter one matches no row with MATCH.</summary>
    public const int SqliteTrigramLength = 3;

    /// <summary>The character that escapes LIKE's wildcards in a pattern.</summary>
    public const char LikeEscape = '!';

    /// <summary>Compile a value for SQLite's trigram table: an FTS5 phrase, its quotes doubled, found anywhere in a value;
    /// one shorter than a trigram as a LIKE pattern, its wildcards escaped, which the table answers by reading every row.
    /// </summary>
    public static SqlitePattern CompileSqlite(string value)
        => value.EnumerateRunes().Count() < SqliteTrigramLength
            ? new SqlitePattern("%" + EscapeLike(value) + "%", IsLike: true)
            : new SqlitePattern("\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"", IsLike: false);

    /// <summary>Escape LIKE's wildcards and the escape character itself, so a value is looked for as it is.</summary>
    public static string EscapeLike(string value)
        => value
            .Replace(LikeEscape.ToString(), $"{LikeEscape}{LikeEscape}", StringComparison.Ordinal)
            .Replace("%", $"{LikeEscape}%", StringComparison.Ordinal)
            .Replace("_", $"{LikeEscape}_", StringComparison.Ordinal);

    internal readonly record struct SqlitePattern(string Text, bool IsLike);

    internal readonly record struct TextSearchInput(bool IsNull, bool IsEmpty, string Text)
    {
        public static TextSearchInput Null { get; } = new(true, false, string.Empty);

        public static TextSearchInput Empty { get; } = new(false, true, string.Empty);
    }
}
