using DocxToMd.Core;

namespace DocxToMd.Tests;

public sealed class MarkdownSearchTests
{
    [Fact]
    public void FindsLiteralCaseInsensitiveAndOverlappingOccurrences()
    {
        var search = new MarkdownSearch();
        search.ReplaceText("aAaA\nA.a");
        search.SetQuery("Aa");
        Assert.Equal(new[] { 0, 1, 2 }, search.Matches);
        search.SetQuery(".");
        Assert.Equal(new[] { 6 }, search.Matches);
        search.SetQuery("");
        Assert.Empty(search.Matches);
    }

    [Fact]
    public void WrapsAcrossAllMatchesNotJustSuggestions()
    {
        var search = new MarkdownSearch();
        search.ReplaceText(string.Concat(Enumerable.Repeat("x ", 25)));
        search.SetQuery("X");
        Assert.Equal(48, search.Move(-1));
        Assert.Equal(0, search.Move(1));
        Assert.Equal(42, search.Choose(21));
        Assert.Equal(44, search.Move(1));
        Assert.Equal(-1, search.Choose(25));
    }

    [Fact]
    public void EditsPreserveQueryAndReplacementClearsIt()
    {
        var search = new MarkdownSearch();
        search.ReplaceText("one");
        search.SetQuery("one");
        search.Move(1);
        search.UpdateText("one ONE");
        Assert.Equal("one", search.Query);
        Assert.Equal(new[] { 0, 4 }, search.Matches);
        Assert.Equal(-1, search.CurrentIndex);
        search.ReplaceText("one");
        Assert.Equal("", search.Query);
        Assert.Empty(search.Matches);
    }

    [Fact]
    public void DescribesLinesAndBoundsLongSnippets()
    {
        var search = new MarkdownSearch();
        search.ReplaceText("first\r\nsecond\rthird\n" + new string('a', 200) + "needle" + new string('b', 200));
        search.SetQuery("needle");
        var description = search.Describe(0);
        Assert.StartsWith("Line 4: …", description);
        Assert.Contains("needle", description);
        Assert.True(description.Length < 150);
    }
}
