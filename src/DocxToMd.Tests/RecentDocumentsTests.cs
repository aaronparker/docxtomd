using System.Text.Json;
using DocxToMd;

namespace DocxToMd.Tests;

public class RecentDocumentsTests
{
    [Fact]
    public void ReusingAPathMovesItToTheFrontWithoutDuplicates()
    {
        var first = Path.GetFullPath("first.md");
        var second = Path.GetFullPath("second.docx");
        var old = DateTimeOffset.Parse("2025-01-01T00:00:00Z");
        var now = old.AddDays(1);
        var entries = new List<RecentDocument> { new(second, old), new(first, old) };

        RecentHistory.Record(entries, [first.ToUpperInvariant()], now);

        Assert.Equal(2, entries.Count);
        Assert.Equal(first, entries[0].Path, ignoreCase: true);
        Assert.Equal(now, entries[0].LastUsed);
        Assert.Equal(second, entries[1].Path);
    }

    [Fact]
    public void AddingMoreThanTwentyRetainsTheLastTwentyInReverseOrder()
    {
        var paths = Enumerable.Range(0, 25).Select(i => Path.GetFullPath($"{i:D2}.docx")).ToArray();

        var entries = RecentHistory.Record([], paths, DateTimeOffset.UtcNow);

        Assert.Equal(paths.Skip(5).Reverse(), entries.Select(entry => entry.Path));
    }

    [Fact]
    public void SerializedEntriesContainOnlyPathAndTimestamp()
    {
        var entry = new RecentDocument(Path.GetFullPath("example.md"), DateTimeOffset.UtcNow);

        using var json = JsonDocument.Parse(JsonSerializer.Serialize(entry));
        Assert.Equal(new[] { "LastUsed", "Path" },
            json.RootElement.EnumerateObject().Select(property => property.Name).Order().ToArray());
    }

    [Fact]
    public void ShortcutResolvesTheCurrentHistoryWithoutExposingThePath()
    {
        var path = Path.GetFullPath("A document \u00e9.md");
        var entry = new RecentDocument(path, DateTimeOffset.UtcNow);
        var arguments = RecentShortcut.Arguments(path);

        Assert.True(RecentShortcut.IsShortcut(arguments));
        Assert.DoesNotContain(path, arguments, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(entry, RecentShortcut.Find(arguments, [entry]));
        Assert.Equal(arguments, RecentShortcut.Arguments(path.ToUpperInvariant()));
        Assert.Null(RecentShortcut.Find(arguments, []));
        Assert.Null(RecentShortcut.Find("--recent-document=invalid", [entry]));
        Assert.False(RecentShortcut.IsShortcut(""));
    }
}
