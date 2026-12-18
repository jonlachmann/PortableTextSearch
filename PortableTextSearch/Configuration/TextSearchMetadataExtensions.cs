using Microsoft.EntityFrameworkCore.Metadata;

namespace PortableTextSearch.Configuration;

internal static class TextSearchMetadataExtensions
{
    private const char Separator = '\u001F';

    public static IReadOnlyList<string> GetTextSearchProperties(this IReadOnlyEntityType entityType)
        => entityType.FindAnnotation(TextSearchAnnotationNames.SearchableProperties)?.Value is string serialized
            ? Deserialize(serialized)
            : [];

    /// <summary>The tokenizer SQLite's text search tables are built with: trigrams, so a value is found within another.</summary>
    public const string SqliteTokenizer = "trigram";

    /// <summary>The tokenizer SQLite tables built before the tokenizer was recorded have: SQLite's default.</summary>
    public const string UnrecordedSqliteTokenizer = "unicode61";

    public static string GetSqliteTokenizer(this IReadOnlyEntityType entityType)
        => entityType.FindAnnotation(TextSearchAnnotationNames.SqliteTokenizer)?.Value as string ?? UnrecordedSqliteTokenizer;

    public static void AddTextSearchProperty(this IMutableEntityType entityType, string propertyName)
    {
        entityType.SetAnnotation(TextSearchAnnotationNames.SqliteTokenizer, SqliteTokenizer);
        var existing = entityType.GetTextSearchProperties();
        if (existing.Contains(propertyName, StringComparer.Ordinal))
        {
            return;
        }

        var updated = existing
            .Concat([propertyName])
            .OrderBy(value => value, StringComparer.Ordinal)
            .ToArray();
        entityType.SetAnnotation(TextSearchAnnotationNames.SearchableProperties, Serialize(updated));
    }

    private static string Serialize(IReadOnlyList<string> propertyNames)
        => string.Join(Separator, propertyNames);

    private static IReadOnlyList<string> Deserialize(string serialized)
        => string.IsNullOrEmpty(serialized)
            ? []
            : serialized.Split(Separator, StringSplitOptions.RemoveEmptyEntries);
}
