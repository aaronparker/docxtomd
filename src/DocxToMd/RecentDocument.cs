using System.Text.Json.Serialization;
using System.Security.Cryptography;
using System.Text;

namespace DocxToMd;

public sealed record RecentDocument(string Path, DateTimeOffset LastUsed)
{
    [JsonIgnore]
    public string Name => System.IO.Path.GetFileName(Path);
    [JsonIgnore]
    public string Folder => System.IO.Path.GetDirectoryName(Path) ?? Path;
    [JsonIgnore]
    public string FileType => IsWord ? "Word" : "Markdown";
    [JsonIgnore]
    public string LastUsedText => $"{LastUsed.LocalDateTime:g}";
    [JsonIgnore]
    public string Description => $"{FileType} · {LastUsedText}";
    [JsonIgnore]
    public string Icon => IsWord ? "ms-appx:///icons/word/document.png" : "ms-appx:///icons/markdown.png";
    [JsonIgnore]
    public bool IsWord => System.IO.Path.GetExtension(Path).Equals(".docx", StringComparison.OrdinalIgnoreCase);

    public override string ToString() => $"{Name}, {Folder}, {Description}";
}

internal static class RecentHistory
{
    internal static List<RecentDocument> Record(
        List<RecentDocument> entries, IEnumerable<string> paths, DateTimeOffset time)
    {
        foreach (var path in paths)
        {
            var fullPath = System.IO.Path.GetFullPath(path);
            entries.RemoveAll(entry => string.Equals(entry.Path, fullPath, StringComparison.OrdinalIgnoreCase));
            entries.Insert(0, new RecentDocument(fullPath, time));
            if (entries.Count > 20) entries.RemoveRange(20, entries.Count - 20);
        }

        return entries;
    }
}

internal static class RecentShortcut
{
    private const string Prefix = "--recent-document=";

    internal static string Arguments(string path) =>
        Prefix + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(System.IO.Path.GetFullPath(path).ToUpperInvariant())));

    internal static bool IsShortcut(string arguments) =>
        arguments.StartsWith(Prefix, StringComparison.Ordinal);

    internal static RecentDocument? Find(string arguments, IEnumerable<RecentDocument> entries) =>
        entries.FirstOrDefault(entry => string.Equals(Arguments(entry.Path), arguments, StringComparison.Ordinal));
}
