using DocxToMd.Core;

namespace DocxToMd.Tests;

public sealed class ConversionBatchTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "docxtomd-batch-test-" + Guid.NewGuid());

    public ConversionBatchTests() => Directory.CreateDirectory(root);

    [Fact]
    public void DiscoveryOnlyIncludesWordFilesAndRequiresOptInForSubfolders()
    {
        var first = AddSource("first.docx");
        var upper = AddSource("UPPER.DOCX");
        AddSource("notes.md");
        var nested = AddSource(Path.Combine("nested", "second.docx"));
        Directory.CreateSymbolicLink(Path.Combine(root, "linked"), Path.Combine(root, "nested"));

        Assert.Equal(new[] { first, upper }, ConversionBatch.DiscoverSources(root));
        Assert.Equal(new[] { first, nested, upper }, ConversionBatch.DiscoverSources(root, includeSubfolders: true));
    }

    [Fact]
    public async Task SelectionAppendsWithoutStartingConversionAndRetryRequiresExplicitConvert()
    {
        var first = AddSource("first.docx");
        var second = AddSource("second.docx");
        var batch = new ConversionBatch();
        Assert.Equal(1, batch.AddFiles([first], root));
        Assert.Equal(1, batch.AddFiles([first.ToUpperInvariant(), second], root));
        Assert.All(batch.Items, item => Assert.Equal(ConversionItemStatus.Pending, item.Status));
        batch.Skip(batch.Items[0]);
        var attempts = new List<string>();
        await batch.RunAsync((item, _) =>
        {
            attempts.Add(item.SourcePath);
            throw new IOException("Unavailable source.");
        }, CancellationToken.None);
        Assert.Equal(new[] { second }, attempts);
        Assert.Equal("Unavailable source.", batch.Items[1].Details);

        batch.Retry(batch.Items[0]);
        batch.Retry(batch.Items[1]);
        Assert.Single(attempts);
        Assert.All(batch.Items, item => Assert.Equal(ConversionItemStatus.Pending, item.Status));
        await batch.RunAsync((item, _) =>
        {
            attempts.Add(item.SourcePath);
            return Task.FromResult(BatchConversionOutcome.Skipped("Confirmation declined."));
        }, CancellationToken.None);
        Assert.Equal(new[] { second, first, second }, attempts);
        Assert.All(batch.Items, item =>
        {
            Assert.Equal(ConversionItemStatus.Skipped, item.Status);
            Assert.Equal("Confirmation declined.", item.Details);
        });
    }

    [Fact]
    public void InvalidAdditionLeavesExistingListUntouched()
    {
        var first = AddSource("first.docx");
        var second = AddSource("second.docx");
        var batch = new ConversionBatch();
        batch.AddFiles([first], root);
        Assert.Throws<FileNotFoundException>(() => batch.AddFiles([second, Path.Combine(root, "missing.docx")], root));
        Assert.Equal(first, Assert.Single(batch.Items).SourcePath);
        Assert.Throws<ArgumentException>(() => batch.AddFiles([AddSource("notes.md")], root));
        Assert.Single(batch.Items);
    }

    [Fact]
    public async Task ListCannotBeChangedDuringConversionAndStopLeavesWorkPending()
    {
        var first = AddSource("first.docx");
        var second = AddSource("second.docx");
        var batch = new ConversionBatch();
        batch.AddFiles([first, second], root);
        using var cancellation = new CancellationTokenSource();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var run = batch.RunAsync(async (_, token) =>
        {
            entered.SetResult();
            await Task.Delay(Timeout.Infinite, token);
            return BatchConversionOutcome.Skipped("Not reached.");
        }, cancellation.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Throws<InvalidOperationException>(() => batch.AddFiles([first], root));
        Assert.Throws<InvalidOperationException>(() => batch.Remove(batch.Items[0]));
        Assert.Throws<InvalidOperationException>(() => batch.Clear());
        Assert.Throws<InvalidOperationException>(() => batch.Skip(batch.Items[1]));
        cancellation.Cancel();
        await run;
        Assert.False(batch.IsRunning);
        Assert.All(batch.Items, item => Assert.Equal(ConversionItemStatus.Pending, item.Status));
        Assert.Contains("Stopped", batch.Items[0].Details);
        batch.Remove(batch.Items[0]);
        Assert.Equal(second, Assert.Single(batch.Items).SourcePath);
    }

    private string AddSource(string relativePath)
    {
        var path = Path.Combine(root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "Source placeholder");
        return path;
    }

    public void Dispose() => Directory.Delete(root, true);
}
