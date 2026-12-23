using System.Text;
using DocxToMd.Core;

namespace DocxToMd.Tests;

public sealed class WordResultSaverFrontmatterTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "docxtomd-save-" + Guid.NewGuid());

    public WordResultSaverFrontmatterTests() => Directory.CreateDirectory(root);

    [Fact]
    public async Task ChangedSourceAfterConversionPreservesBothFiles()
    {
        var markdown = Path.Combine(root, "source.md");
        var destination = Path.Combine(root, "output.docx");
        await File.WriteAllTextAsync(markdown, "External edit");
        await File.WriteAllTextAsync(destination, "Original Word");
        var snapshot = await WordResultSaver.CaptureSnapshotAsync(destination);

        await Assert.ThrowsAsync<IOException>(() => WordResultSaver.SaveAsync(
            ReferenceFiles.GetPath("Lorem Ipsum document.docx"), markdown, destination, snapshot,
            "Original Markdown", "---\ntemplate: test\n---\nOriginal Markdown"));

        Assert.Equal("External edit", await File.ReadAllTextAsync(markdown));
        Assert.Equal("Original Word", await File.ReadAllTextAsync(destination));
        Assert.Empty(Directory.GetFiles(root, ".docxtomd-*"));
    }

    [Fact]
    public async Task StagingFailurePreservesBothFiles()
    {
        var markdown = Path.Combine(root, "source.md");
        var destination = Path.Combine(root, "output.docx");
        await File.WriteAllTextAsync(markdown, "Original Markdown");
        await File.WriteAllTextAsync(destination, "Original Word");
        var snapshot = await WordResultSaver.CaptureSnapshotAsync(destination);

        await Assert.ThrowsAnyAsync<Exception>(() => WordResultSaver.SaveAsync(
            ReferenceFiles.GetPath("Lorem Ipsum document.docx"), markdown, destination, snapshot,
            "Original Markdown", "\ud800"));

        Assert.Equal("Original Markdown", await File.ReadAllTextAsync(markdown));
        Assert.Equal("Original Word", await File.ReadAllTextAsync(destination));
        Assert.Empty(Directory.GetFiles(root, ".docxtomd-*"));
    }

    [Fact]
    public async Task ChangedDestinationPreservesMarkdownAndDestination()
    {
        var markdown = Path.Combine(root, "source.md");
        var destination = Path.Combine(root, "output.docx");
        await File.WriteAllTextAsync(markdown, "Original Markdown");
        await File.WriteAllTextAsync(destination, "Original Word");
        var snapshot = await WordResultSaver.CaptureSnapshotAsync(destination);
        await File.WriteAllTextAsync(destination, "External Word edit");

        await Assert.ThrowsAsync<OutputChangedException>(() => WordResultSaver.SaveAsync(
            ReferenceFiles.GetPath("Lorem Ipsum document.docx"), markdown, destination, snapshot,
            "Original Markdown", "Updated Markdown"));

        Assert.Equal("Original Markdown", await File.ReadAllTextAsync(markdown));
        Assert.Equal("External Word edit", await File.ReadAllTextAsync(destination));
        Assert.Empty(Directory.GetFiles(root, ".docxtomd-*"));
    }

    [Fact]
    public async Task SuccessfulSavePreservesMarkdownEncoding()
    {
        var markdown = Path.Combine(root, "source.md");
        var destination = Path.Combine(root, "output.docx");
        var encoding = new UnicodeEncoding(false, true, true);
        await File.WriteAllTextAsync(markdown, "Original", encoding);
        var snapshot = await WordResultSaver.CaptureSnapshotAsync(destination);

        await WordResultSaver.SaveAsync(ReferenceFiles.GetPath("Lorem Ipsum document.docx"),
            markdown, destination, snapshot, "Original", "Updated");

        Assert.Equal(encoding.GetPreamble().Concat(encoding.GetBytes("Updated")), await File.ReadAllBytesAsync(markdown));
        Assert.True(File.Exists(destination));
        Assert.Empty(Directory.GetFiles(root, ".docxtomd-*"));
    }

    public void Dispose() => Directory.Delete(root, true);
}
