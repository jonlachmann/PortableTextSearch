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

    /// <summary>The value as an FTS5 phrase, its quotes doubled.</summary>
    public static string? CompileSqliteMatch(string? value)
    {
        var parsed = Parse(value);
        if (parsed.IsNull)
        {
            return null;
        }

        return parsed.IsEmpty ? string.Empty : "\"" + parsed.Text.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    }

    internal readonly record struct TextSearchInput(bool IsNull, bool IsEmpty, string Text)
    {
        public static TextSearchInput Null { get; } = new(true, false, string.Empty);

        public static TextSearchInput Empty { get; } = new(false, true, string.Empty);
    }
}
