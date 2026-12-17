using System.Text.Json;
using System.Text.Json.Serialization;

namespace DocxToMd;

[JsonSerializable(typeof(List<RecentDocument>))]
internal partial class RecentDocumentsJsonContext : JsonSerializerContext;

internal static class RecentDocuments
{
    private const string Key = "RecentDocuments";

    internal static List<RecentDocument> Read()
    {
        if (AppSettings.GetValue(Key) is not string json) return [];
        return JsonSerializer.Deserialize(json, RecentDocumentsJsonContext.Default.ListRecentDocument)
            ?? throw new InvalidDataException("Recent document history is invalid.");
    }

    internal static void Record(IEnumerable<string> paths)
    {
        Write(RecentHistory.Record(Read(), paths, DateTimeOffset.UtcNow));
    }

    internal static void Remove(string path)
    {
        var entries = Read();
        entries.RemoveAll(entry => string.Equals(entry.Path, path, StringComparison.OrdinalIgnoreCase));
        Write(entries);
    }

    internal static void Clear() => AppSettings.SetValue(Key, null);

    private static void Write(List<RecentDocument> entries) =>
        AppSettings.SetValue(Key, JsonSerializer.Serialize(entries, RecentDocumentsJsonContext.Default.ListRecentDocument));
}
