using System.Collections.ObjectModel;
using System.ComponentModel;

namespace DocxToMd.Core;

public enum ConversionItemStatus
{
    Pending,
    Converting,
    Succeeded,
    Failed,
    Skipped
}

public sealed class ConversionItem : INotifyPropertyChanged
{
    internal ConversionItem(string sourcePath, string? destinationFolder)
    {
        var source = new FileInfo(sourcePath);
        SourcePath = source.FullName;
        Size = $"Size: {source.Length:N0} bytes";
        Modified = $"Modified: {source.LastWriteTime:g}";
        Destination = destinationFolder is null ? null : Path.Combine(destinationFolder, NameWithoutExtension + ".md");
    }

    public string SourcePath { get; }
    public string Name => Path.GetFileName(SourcePath);
    private string NameWithoutExtension => Path.GetFileNameWithoutExtension(SourcePath);
    public string Size { get; }
    public string Modified { get; }
    public ConversionItemStatus Status { get; private set; }
    public string StatusLabel => Status == ConversionItemStatus.Succeeded ? "Completed" : Status.ToString();
    public string Details { get; private set; } = "Ready to convert.";
    public string? Destination { get; private set; }
    public string DestinationText => Destination is null ? "Choose a destination when converting." : $"Output: {Destination}";
    public ConversionResult? Result { get; internal set; }
    public MarkdownDocument? Preview { get; internal set; }
    public ConversionDiagnostics? Diagnostics { get; private set; }
    public bool CanSkip => Status == ConversionItemStatus.Pending;
    public bool CanRetry => Status is ConversionItemStatus.Failed or ConversionItemStatus.Skipped;
    public string AccessibleName => $"{Name}, {StatusLabel}. {SourcePath}. {Details}";
    public event PropertyChangedEventHandler? PropertyChanged;

    public void SetDestination(string folder)
    {
        Destination = Path.Combine(folder, NameWithoutExtension + ".md");
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DestinationText)));
    }

    public void SetDiagnostics(ConversionDiagnostics diagnostics)
    {
        Diagnostics = diagnostics;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Diagnostics)));
    }

    internal void SetStatus(ConversionItemStatus status, string details)
    {
        Status = status;
        Details = details;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    }
}

public sealed record BatchConversionOutcome(ConversionResult? Result, MarkdownDocument? Preview, string Details)
{
    public static BatchConversionOutcome Saved(ConversionResult result, MarkdownDocument? preview) =>
        new(result, preview, result.Warnings.Length == 0 ? "Saved successfully." : result.Warnings);

    public static BatchConversionOutcome Skipped(string reason) => new(null, null, reason);
}

public sealed class ConversionBatch
{
    private readonly ObservableCollection<ConversionItem> items = [];

    public ConversionBatch() => Items = new ReadOnlyObservableCollection<ConversionItem>(items);

    public ReadOnlyObservableCollection<ConversionItem> Items { get; }
    public bool IsRunning { get; private set; }
    public bool HasPending => items.Any(item => item.Status == ConversionItemStatus.Pending);
    public event EventHandler? Changed;

    public int AddFiles(IEnumerable<string> paths, string? destinationFolder)
    {
        EnsureIdle();
        var added = new List<ConversionItem>();
        var sources = items.Select(item => item.SourcePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var path in paths)
        {
            var fullPath = Path.GetFullPath(path);
            if (!Path.GetExtension(fullPath).Equals(".docx", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException($"Only Word source documents can be added: {path}", nameof(paths));
            if (sources.Add(fullPath)) added.Add(new ConversionItem(fullPath, destinationFolder));
        }
        foreach (var item in added)
        {
            items.Add(item);
            Changed?.Invoke(this, EventArgs.Empty);
        }
        return added.Count;
    }

    public static string[] DiscoverSources(string folder, bool includeSubfolders = false) =>
        Directory.EnumerateFiles(folder, "*", new EnumerationOptions
        {
            RecurseSubdirectories = includeSubfolders,
            IgnoreInaccessible = false,
            AttributesToSkip = FileAttributes.ReparsePoint
        })
        .Where(path => Path.GetExtension(path).Equals(".docx", StringComparison.OrdinalIgnoreCase))
        .Order(StringComparer.OrdinalIgnoreCase)
        .ToArray();

    public void Remove(ConversionItem item)
    {
        EnsureIdleItem(item);
        item.Result?.Dispose();
        items.Remove(item);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Clear()
    {
        EnsureIdle();
        foreach (var item in items.ToArray()) Remove(item);
    }

    public void Skip(ConversionItem item)
    {
        EnsureIdleItem(item);
        if (!item.CanSkip) throw new InvalidOperationException("Only a pending file can be skipped.");
        item.SetStatus(ConversionItemStatus.Skipped, "Skipped by the user.");
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Retry(ConversionItem item)
    {
        EnsureIdleItem(item);
        if (!item.CanRetry) throw new InvalidOperationException("Only a failed or skipped file can be retried.");
        item.SetStatus(ConversionItemStatus.Pending, "Ready to retry. Select Convert to continue.");
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public IReadOnlyList<string> FindOutputConflicts(ConversionResult result, string destination)
    {
        var reserved = items.Where(item => item.Result?.Destination is not null)
            .SelectMany(item => ResultSaver.OutputPaths(item.Result!, item.Result!.Destination!))
            .Concat(items.Select(item => item.SourcePath))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return ResultSaver.OutputPaths(result, destination).Where(reserved.Contains).ToArray();
    }

    public async Task RunAsync(
        Func<ConversionItem, CancellationToken, Task<BatchConversionOutcome>> convert,
        CancellationToken cancellationToken)
    {
        EnsureIdle();
        IsRunning = true;
        Changed?.Invoke(this, EventArgs.Empty);
        try
        {
            foreach (var item in items.Where(item => item.Status == ConversionItemStatus.Pending).ToArray())
            {
                if (cancellationToken.IsCancellationRequested) break;
                item.SetStatus(ConversionItemStatus.Converting, "Converting and saving...");
                Changed?.Invoke(this, EventArgs.Empty);
                try
                {
                    var outcome = await convert(item, cancellationToken);
                    item.Result = outcome.Result;
                    item.Preview = outcome.Preview;
                    item.SetStatus(outcome.Result is null ? ConversionItemStatus.Skipped : ConversionItemStatus.Succeeded,
                        outcome.Details);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    item.SetStatus(ConversionItemStatus.Pending, "Stopped. Select Convert to continue.");
                    break;
                }
                catch (Exception ex)
                {
                    item.SetStatus(ConversionItemStatus.Failed, ex.Message);
                }
                finally { Changed?.Invoke(this, EventArgs.Empty); }
            }
        }
        finally
        {
            IsRunning = false;
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    private void EnsureIdle()
    {
        if (IsRunning) throw new InvalidOperationException("Stop conversion before changing the conversion list.");
    }

    private void EnsureIdleItem(ConversionItem item)
    {
        EnsureIdle();
        if (!items.Contains(item)) throw new ArgumentException("The file is not in this conversion list.", nameof(item));
    }
}
