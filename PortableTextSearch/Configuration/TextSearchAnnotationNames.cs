namespace PortableTextSearch.Configuration;

internal static class TextSearchAnnotationNames
{
    public const string SearchableProperties = "PortableTextSearch:SearchableProperties";

    /// <summary>The tokenizer an entity's SQLite text search table is built with; a model from before it was recorded has
    /// none, and its tables were built with SQLite's default one, which a migration then rebuilds.</summary>
    public const string SqliteTokenizer = "PortableTextSearch:SqliteTokenizer";
}
