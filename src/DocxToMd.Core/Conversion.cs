using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text;
using Markdig;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace DocxToMd.Core;

public sealed class ConversionResult : IDisposable
{
    internal ConversionResult(string directory, string source, string text, string warnings, HashSet<string> assets)
        => (DirectoryPath, SourcePath, Text, Warnings, Assets) = (directory, source, text, warnings, assets);
    public DocumentProperties DocumentProperties { get; internal set; } = new();

    public string DirectoryPath { get; }
    public string SourcePath { get; }
    public string Text { get; set; }
    public string Warnings { get; }
    public IReadOnlySet<string> Assets { get; }
    public string? Destination { get; set; }
    public bool IsUnsaved { get; set; } = true;
    public OutputSnapshot? SavedSnapshot { get; internal set; }

    public MarkdownDocument Render() => DocumentLoader.Render(Path.Combine(DirectoryPath, "result.md"), Text, Assets);

    public void Dispose()
    {
        if (Directory.Exists(DirectoryPath)) Directory.Delete(DirectoryPath, true);
    }
}

public sealed class OutputSnapshot
{
    private readonly Dictionary<string, OutputFileState> files;

    internal OutputSnapshot(Dictionary<string, OutputFileState> files) => this.files = files;

    public IReadOnlyList<string> ExistingFiles => files
        .Where(entry => entry.Value.Exists && !entry.Value.IsDirectory)
        .Select(entry => entry.Key)
        .ToArray();

    public IReadOnlyList<string> DirectoryPaths => files
        .Where(entry => entry.Value.IsDirectory)
        .Select(entry => entry.Key)
        .ToArray();

    public IReadOnlyList<string> ChangedPaths(OutputSnapshot other)
    {
        var paths = files.Keys.Concat(other.files.Keys).Distinct(StringComparer.OrdinalIgnoreCase);
        return paths.Where(path =>
                !files.TryGetValue(path, out var current) ||
                !other.files.TryGetValue(path, out var next) ||
                current != next)
            .ToArray();
    }

    public bool Matches(OutputSnapshot other) => ChangedPaths(other).Count == 0;

    public IReadOnlyList<string> ChangedPathsFrom(OutputSnapshot expected)
    {
        return files.Where(entry =>
                !expected.files.TryGetValue(entry.Key, out var previous) ||
                entry.Value != previous)
            .Select(entry => entry.Key)
            .ToArray();
    }

    internal IReadOnlyCollection<string> Paths => files.Keys;

    internal OutputFileState GetState(string path) => files[Path.GetFullPath(path)];

    internal static OutputSnapshot Create(Dictionary<string, OutputFileState> files) => new(files);
}

public sealed class OutputChangedException(IReadOnlyList<string> paths)
    : IOException($"Required output changed before it could be saved: {string.Join(", ", paths)}")
{
    public IReadOnlyList<string> Paths { get; } = paths;
}

internal readonly record struct OutputFileState(
    bool Exists, bool IsDirectory, long Length, long LastWriteTicks, string? Hash);

public static class PandocConverter
{
    public static async Task<ConversionResult> ConvertAsync(string executable, string source, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        source = Path.GetFullPath(source);
        if (!File.Exists(source))
            throw new FileNotFoundException("The source document is unavailable. Select it again and retry.", source);

        var directory = Path.Combine(Path.GetTempPath(), "DocxToMd", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var snapshot = Path.Combine(directory, "source.docx");
            await CopySourceSnapshotAsync(source, snapshot, cancellationToken).ConfigureAwait(false);
            var firstTitleText = WordTitleText.ReadFirstTitleText(snapshot);
            WordTableOfContents tableOfContents;
            string floatingWarnings;
            try
            {
                tableOfContents = WordTableOfContents.Prepare(snapshot);
                WordTitleText.Prepare(snapshot);
                cancellationToken.ThrowIfCancellationRequested();
                floatingWarnings = WordFloatingObjects.Prepare(snapshot);
            }
            catch (InvalidDataException ex)
            {
                throw new InvalidOperationException("The source document is not a valid DOCX file.", ex);
            }
            cancellationToken.ThrowIfCancellationRequested();
            var start = new ProcessStartInfo(executable)
            {
                WorkingDirectory = directory,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            foreach (var argument in new[] { "--from=docx", "--to=gfm-raw_html", "--wrap=none", "--extract-media=assets", snapshot })
                start.ArgumentList.Add(argument);
            using var process = Process.Start(start) ?? throw new InvalidOperationException("Pandoc could not be started.");
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            try { await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false); }
            catch (OperationCanceledException)
            {
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) when (process.HasExited) { }
                await process.WaitForExitAsync().ConfigureAwait(false);
                await Task.WhenAll(output, error).ConfigureAwait(false);
                throw;
            }
            var text = await output.ConfigureAwait(false);
            var warnings = await error.ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (process.ExitCode != 0)
                throw new InvalidOperationException($"Pandoc failed (exit code {process.ExitCode}). {warnings}".Trim());
            (text, warnings) = tableOfContents.Complete(text, warnings);
            warnings = string.Join(Environment.NewLine,
                new[] { warnings, floatingWarnings }.Where(warning => !string.IsNullOrWhiteSpace(warning)));
            cancellationToken.ThrowIfCancellationRequested();
            var assetsDirectory = Path.Combine(directory, "assets");
            var assets = Directory.Exists(assetsDirectory)
                ? Directory.EnumerateFiles(assetsDirectory, "*", SearchOption.AllDirectories)
                    .Select(file => Path.GetRelativePath(directory, file).Replace('\\', '/'))
                    .ToHashSet(StringComparer.Ordinal)
                : new HashSet<string>(StringComparer.Ordinal);
            var properties = DocumentPropertiesPackage.Read(snapshot);
            if (!properties.BuiltIn.TryGetValue("title", out var documentTitle) ||
                string.IsNullOrWhiteSpace(documentTitle))
            {
                if (!string.IsNullOrWhiteSpace(firstTitleText))
                    properties.BuiltIn["title"] = firstTitleText;
            }
            text = Frontmatter.Merge(text, properties);
            var result = new ConversionResult(directory, source, text, warnings.Trim(), assets)
            {
                DocumentProperties = properties
            };
            return result;
        }
        catch (Exception failure)
        {
            try
            {
                if (Directory.Exists(directory)) Directory.Delete(directory, true);
            }
            catch (Exception cleanupFailure)
            {
                throw new IOException(
                    $"Conversion failed: {failure.Message} Temporary conversion data could not be removed from {directory}.",
                    new AggregateException(failure, cleanupFailure));
            }
            throw;
        }
    }

    private static async Task CopySourceSnapshotAsync(string source, string destination, CancellationToken cancellationToken)
    {
        var before = new FileInfo(source);
        before.Refresh();
        if (!before.Exists)
            throw new FileNotFoundException("The source document is unavailable. Select it again and retry.", source);
        var originalLength = before.Length;
        var originalWriteTime = before.LastWriteTimeUtc;

        await using (var input = new FileStream(source, FileMode.Open, FileAccess.Read,
                         FileShare.ReadWrite | FileShare.Delete, 128 * 1024,
                         FileOptions.Asynchronous | FileOptions.SequentialScan))
        await using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write,
                         FileShare.None, 128 * 1024,
                         FileOptions.Asynchronous | FileOptions.SequentialScan))
        {
            if (input.Length != originalLength)
                throw SourceChanged(source);
            await input.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
            await output.FlushAsync(cancellationToken).ConfigureAwait(false);
            if (input.Length != originalLength || output.Length != originalLength)
                throw SourceChanged(source);
        }

        cancellationToken.ThrowIfCancellationRequested();
        var after = new FileInfo(source);
        after.Refresh();
        if (!after.Exists || after.Length != originalLength || after.LastWriteTimeUtc != originalWriteTime)
            throw SourceChanged(source);
    }

    private static IOException SourceChanged(string source) =>
        new($"The source document changed while it was being copied: {source}. Retry the conversion.");
}

public static class ResultSaver
{
    public static IReadOnlyList<string> OutputPaths(ConversionResult result, string destination)
    {
        var (_, assets) = Rewrite(result, destination);
        return new[] { Path.GetFullPath(destination) }.Concat(assets.Values).ToArray();
    }

    public static async Task<OutputSnapshot> CaptureSnapshotAsync(
        ConversionResult result, string destination, CancellationToken cancellationToken = default)
    {
        var files = new Dictionary<string, OutputFileState>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in OutputPaths(result, destination))
        {
            var fullPath = Path.GetFullPath(path);
            files.Add(fullPath, await CaptureFileStateAsync(fullPath, cancellationToken).ConfigureAwait(false));
        }
        return OutputSnapshot.Create(files);
    }

    public static async Task SaveAsync(
        ConversionResult result, string destination, OutputSnapshot expectedSnapshot,
        CancellationToken cancellationToken = default)
    {
        destination = Path.GetFullPath(destination);
        if (string.Equals(destination, Path.GetFullPath(result.SourcePath), StringComparison.OrdinalIgnoreCase))
            throw new IOException("The source document cannot be used as the output destination.");

        var (text, assets) = Rewrite(result, destination);
        var destinationDirectory = Path.GetDirectoryName(destination)!;
        if (!Directory.Exists(destinationDirectory))
            throw new DirectoryNotFoundException($"The destination folder is unavailable: {destinationDirectory}");

        var outputs = new List<(string Target, string? Source, string? Text)>();
        foreach (var asset in assets)
        {
            var source = Path.GetFullPath(Path.Combine(result.DirectoryPath, asset.Key.Replace('/', Path.DirectorySeparatorChar)));
            var assetRoot = Path.GetFullPath(Path.Combine(result.DirectoryPath, "assets"))
                .TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!source.StartsWith(assetRoot, StringComparison.OrdinalIgnoreCase) || !File.Exists(source))
                throw new InvalidDataException($"An extracted image is unavailable: {asset.Key}");
            outputs.Add((asset.Value, source, null));
        }
        outputs.Add((destination, null, text));
        EnsureSnapshotMatchesTargets(expectedSnapshot, outputs.Select(output => output.Target));

        var transactionDirectory = Path.Combine(destinationDirectory, $".docxtomd-save-{Guid.NewGuid():N}");
        var actions = new List<CommitAction>();
        var failure = (Exception?)null;
        var preserveRecoveryData = false;
        try
        {
            Directory.CreateDirectory(transactionDirectory);
            var prepared = new List<PreparedOutput>(outputs.Count);
            for (var index = 0; index < outputs.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var output = outputs[index];
                var staged = Path.Combine(transactionDirectory, "new", index.ToString("D6"));
                Directory.CreateDirectory(Path.GetDirectoryName(staged)!);
                if (output.Source is not null)
                {
                    await using var input = new FileStream(output.Source, FileMode.Open, FileAccess.Read,
                        FileShare.Read, 128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
                    await using var targetStream = new FileStream(staged, FileMode.CreateNew, FileAccess.Write,
                        FileShare.None, 128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
                    await input.CopyToAsync(targetStream, cancellationToken).ConfigureAwait(false);
                    await targetStream.FlushAsync(cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    await File.WriteAllTextAsync(staged, output.Text!, new UTF8Encoding(false), cancellationToken)
                        .ConfigureAwait(false);
                }

                var target = Path.GetFullPath(output.Target);
                prepared.Add(new PreparedOutput(target, staged,
                    Path.Combine(transactionDirectory, "backup", index.ToString("D6")),
                    expectedSnapshot.GetState(target),
                    await CaptureFileStateAsync(staged, cancellationToken).ConfigureAwait(false)));
            }

            var currentSnapshot = await CaptureSnapshotAsync(result, destination, cancellationToken).ConfigureAwait(false);
            var changedPaths = expectedSnapshot.ChangedPaths(currentSnapshot);
            if (changedPaths.Count > 0) throw new OutputChangedException(changedPaths);

            foreach (var output in prepared)
            {
                cancellationToken.ThrowIfCancellationRequested();
                RejectReparsePoints(output.Target);
                var current = await CaptureFileStateAsync(output.Target, cancellationToken).ConfigureAwait(false);
                if (current != output.ExpectedState) throw new OutputChangedException([output.Target]);
                if (current.IsDirectory)
                    throw new IOException($"A folder already occupies a required output file path: {output.Target}");

                var action = new CommitAction(output);
                actions.Add(action);
                if (current.Exists)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(output.Backup)!);
                    File.Move(output.Target, output.Backup);
                    action.BackupMoved = true;
                    var moved = await CaptureFileStateAsync(output.Backup, cancellationToken).ConfigureAwait(false);
                    if (moved != output.ExpectedState)
                    {
                        File.Move(output.Backup, output.Target);
                        action.BackupMoved = false;
                        throw new OutputChangedException([output.Target]);
                    }
                }

                var targetDirectory = Path.GetDirectoryName(output.Target)!;
                action.CreatedDirectories.AddRange(MissingDirectories(targetDirectory));
                Directory.CreateDirectory(targetDirectory);
                RejectReparsePoints(output.Target);
                File.Move(output.Staged, output.Target);
                action.Installed = true;
            }

            var savedFiles = prepared.ToDictionary(
                output => output.Target, output => output.StagedState, StringComparer.OrdinalIgnoreCase);
            result.Destination = destination;
            result.SavedSnapshot = OutputSnapshot.Create(savedFiles);
            result.IsUnsaved = false;
        }
        catch (Exception ex)
        {
            var recoveryIssues = await RollbackAsync(actions).ConfigureAwait(false);
            if (recoveryIssues.Count > 0)
            {
                preserveRecoveryData = true;
                failure = new IOException(
                    $"Saving failed: {ex.Message} Recovery was incomplete. Output that may have changed: " +
                    $"{string.Join("; ", recoveryIssues)}. Recovery files were retained at {transactionDirectory}.",
                    new AggregateException(ex));
            }
            else
            {
                failure = ex;
            }
        }

        Exception? cleanupFailure = null;
        if (!preserveRecoveryData && Directory.Exists(transactionDirectory))
        {
            try { Directory.Delete(transactionDirectory, true); }
            catch (Exception ex) { cleanupFailure = ex; }
        }

        if (failure is not null)
        {
            if (cleanupFailure is not null)
                failure = new IOException(
                    $"{failure.Message} Temporary save data could not be removed from {transactionDirectory}.",
                    new AggregateException(failure, cleanupFailure));
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
        if (cleanupFailure is not null)
            throw new IOException(
                $"The output was saved, but temporary recovery data could not be removed from {transactionDirectory}.",
                cleanupFailure);
    }

    private static async Task<List<string>> RollbackAsync(IReadOnlyList<CommitAction> actions)
    {
        var issues = new List<string>();
        foreach (var action in actions.Reverse())
        {
            if (action.Installed)
            {
                try
                {
                    var current = await CaptureFileStateAsync(action.Output.Target, CancellationToken.None).ConfigureAwait(false);
                    if (current != action.Output.StagedState)
                    {
                        issues.Add($"{action.Output.Target} was changed after replacement and was left in place");
                        continue;
                    }
                    File.Delete(action.Output.Target);
                }
                catch (Exception ex)
                {
                    issues.Add($"{action.Output.Target} could not be removed ({ex.Message})");
                    continue;
                }
            }

            if (action.BackupMoved)
            {
                try
                {
                    if (File.Exists(action.Output.Target) || Directory.Exists(action.Output.Target))
                    {
                        issues.Add($"{action.Output.Target} now exists, so its original version could not be restored");
                        continue;
                    }
                    Directory.CreateDirectory(Path.GetDirectoryName(action.Output.Target)!);
                    File.Move(action.Output.Backup, action.Output.Target);
                }
                catch (Exception ex)
                {
                    issues.Add($"{action.Output.Target} could not be restored ({ex.Message})");
                }
            }

            foreach (var directory in action.CreatedDirectories)
            {
                try
                {
                    if (Directory.Exists(directory) && !Directory.EnumerateFileSystemEntries(directory).Any())
                        Directory.Delete(directory);
                }
                catch (Exception ex)
                {
                    issues.Add($"{directory} could not be cleaned up ({ex.Message})");
                }
            }
        }
        return issues;
    }

    private static async Task<OutputFileState> CaptureFileStateAsync(string path, CancellationToken cancellationToken)
    {
        RejectReparsePoints(path);
        FileAttributes attributes;
        try { attributes = File.GetAttributes(path); }
        catch (FileNotFoundException) { return default; }
        catch (DirectoryNotFoundException) { return default; }

        if ((attributes & FileAttributes.Directory) != 0)
        {
            var directory = new DirectoryInfo(path);
            directory.Refresh();
            return new OutputFileState(true, true, 0, directory.LastWriteTimeUtc.Ticks, null);
        }

        var before = new FileInfo(path);
        before.Refresh();
        if (!before.Exists) return default;
        var length = before.Length;
        var writeTime = before.LastWriteTimeUtc;
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete, 128 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        var hash = Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false));
        var after = new FileInfo(path);
        after.Refresh();
        if (!after.Exists || after.Length != length || after.LastWriteTimeUtc != writeTime)
            throw new OutputChangedException([path]);
        return new OutputFileState(true, false, length, writeTime.Ticks, hash);
    }

    private static void EnsureSnapshotMatchesTargets(OutputSnapshot snapshot, IEnumerable<string> targets)
    {
        var expected = targets.Select(Path.GetFullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var captured = snapshot.Paths.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!expected.SetEquals(captured))
            throw new ArgumentException("The output snapshot does not match the files required by this save.", nameof(snapshot));
    }

    private static IEnumerable<string> MissingDirectories(string path)
    {
        var missing = new Stack<string>();
        var current = Path.GetFullPath(path);
        while (!Directory.Exists(current))
        {
            missing.Push(current);
            var parent = Path.GetDirectoryName(current);
            if (parent is null || string.Equals(parent, current, StringComparison.OrdinalIgnoreCase)) break;
            current = parent;
        }
        return missing.Reverse();
    }

    private static void RejectReparsePoints(string path)
    {
        var current = Path.GetPathRoot(path)!;
        foreach (var part in Path.GetRelativePath(current, path).Split(Path.DirectorySeparatorChar))
        {
            current = Path.Combine(current, part);
            try
            {
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException($"The output path contains a filesystem link: {current}");
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
    }

    private static (string Text, Dictionary<string, string> Assets) Rewrite(ConversionResult result, string destination)
    {
        destination = Path.GetFullPath(destination);
        var folder = Path.GetFileNameWithoutExtension(destination) + ".assets";
        var destinationDirectory = Path.GetDirectoryName(destination)!;
        var assets = new Dictionary<string, string>(StringComparer.Ordinal);
        var edits = new Dictionary<(int Start, int End), string>();
        var properties = new DocumentProperties();
        foreach (var pair in result.DocumentProperties.BuiltIn)
            properties.BuiltIn[pair.Key] = pair.Value;
        foreach (var pair in result.DocumentProperties.Custom)
            properties.Custom[pair.Key] = pair.Value;

        if (properties.BuiltIn.TryGetValue("template", out var template) &&
            !string.IsNullOrWhiteSpace(template))
        {
            var sourceTemplate = Path.IsPathRooted(template)
                ? template
                : Path.GetFullPath(template, Path.GetDirectoryName(result.SourcePath)!);
            if (File.Exists(sourceTemplate))
            {
                var relative = Path.GetRelativePath(destinationDirectory, sourceTemplate);
                properties.BuiltIn["template"] =
                    relative.StartsWith(".\\", StringComparison.Ordinal) ||
                    relative.StartsWith("../", StringComparison.Ordinal)
                        ? relative
                        : relative.Replace('\\', '/');
            }
        }

        var text = Frontmatter.Merge(result.Text, properties);
        var parsedFrontmatter = Frontmatter.Parse(text);
        var body = parsedFrontmatter.Body;
        var parsed = Markdown.Parse(body, new MarkdownPipelineBuilder().UsePreciseSourceLocation().EnableTrackTrivia().Build());
        foreach (var link in parsed.Descendants<LinkInline>().Where(link => link.IsImage))
        {
            var url = link.GetDynamicUrl?.Invoke() ?? link.Url ?? "";
            if (!result.Assets.Contains(url)) continue;
            var relative = url["assets/".Length..];
            var outputUrl = Uri.EscapeDataString(folder) + "/" + string.Join("/", relative.Split('/').Select(Uri.EscapeDataString));
            var span = link.Reference?.UrlSpan ?? link.UrlSpan;
            if (span.Start < 0 || span.End < span.Start || span.End >= body.Length)
                throw new InvalidDataException("An image reference could not be safely rewritten. Save was not completed.");
            var fragment = body.Substring(span.Start, span.End - span.Start + 1);
            if (!string.Equals(fragment, url, StringComparison.Ordinal))
                throw new InvalidDataException("An image reference could not be safely rewritten. Save was not completed.");
            edits[(span.Start, span.End)] = outputUrl;
            assets[url] = Path.Combine(destinationDirectory, folder, relative.Replace('/', Path.DirectorySeparatorChar));
        }
        foreach (var edit in edits.OrderByDescending(e => e.Key.Start))
            body = body.Remove(edit.Key.Start, edit.Key.End - edit.Key.Start + 1).Insert(edit.Key.Start, edit.Value);
        text = parsedFrontmatter.HasFrontmatter
            ? text[..(text.Length - parsedFrontmatter.Body.Length)] + body
            : body;
        return (text, assets);
    }

    private sealed record PreparedOutput(
        string Target, string Staged, string Backup, OutputFileState ExpectedState, OutputFileState StagedState);

    private sealed class CommitAction(PreparedOutput output)
    {
        public PreparedOutput Output { get; } = output;
        public bool BackupMoved { get; set; }
        public bool Installed { get; set; }
        public List<string> CreatedDirectories { get; } = [];
    }
}
