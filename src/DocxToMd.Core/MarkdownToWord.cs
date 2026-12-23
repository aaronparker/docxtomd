using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using Markdig;
using Markdig.Extensions.AutoIdentifiers;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace DocxToMd.Core;

public readonly record struct ConversionAvailability(bool ToMarkdown, bool ToWord);

public static class ConversionEligibility
{
    public static ConversionAvailability GetAvailability(
        bool hasWordSource, bool isOpenedMarkdownDocument, bool isEditableMarkdownResult, bool isBusy)
    {
        return new ConversionAvailability(
            hasWordSource && !isBusy,
            isOpenedMarkdownDocument && !hasWordSource && !isEditableMarkdownResult && !isBusy);
    }
}

public sealed class ReferenceDocumentPreference
{
    private static readonly HashSet<string> SupportedExtensions =
        new(StringComparer.OrdinalIgnoreCase) { ".docx", ".docm", ".dotm", ".dotx" };

    public ReferenceDocumentPreference(string appDataPath, string? customPath = null)
    {
        DefaultPath = Path.Combine(Path.GetFullPath(appDataPath), "Microsoft", "Templates", "Normal.dotm");
        CustomPath = string.IsNullOrWhiteSpace(customPath) ? null : Path.GetFullPath(customPath);
    }

    public string DefaultPath { get; }
    public string? CustomPath { get; private set; }
    public string EffectivePath => CustomPath ?? DefaultPath;

    public async Task SelectAsync(string executable, string path, CancellationToken cancellationToken = default)
    {
        var validatedPath = await ReferenceDocumentValidator.ValidateAsync(executable, path, cancellationToken)
            .ConfigureAwait(false);
        CustomPath = validatedPath;
    }

    public void Reset() => CustomPath = null;

    public async Task<string?> ResolveForConversionAsync(
        string executable, CancellationToken cancellationToken = default)
    {
        var path = CustomPath ?? DefaultPath;
        if (CustomPath is null)
        {
            try { _ = File.GetAttributes(path); }
            catch (FileNotFoundException) { return null; }
            catch (DirectoryNotFoundException) { return null; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new InvalidOperationException($"The default Reference document could not be accessed: {path}", ex);
            }
        }

        try
        {
            return await ReferenceDocumentValidator.ValidateAsync(executable, path, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            var kind = CustomPath is null ? "default" : "selected";
            throw new InvalidOperationException(
                $"The {kind} Reference document is unavailable, unreadable, or incompatible with bundled Pandoc: {path}. {ex.Message}",
                ex);
        }
    }

    internal static void EnsureSupportedExtension(string path)
    {
        if (!SupportedExtensions.Contains(Path.GetExtension(path)))
            throw new InvalidDataException("Reference documents must use .docx, .docm, .dotm, or .dotx.");
    }
}

public static class ReferenceDocumentValidator
{
    public static async Task<string> ValidateAsync(
        string executable, string path, CancellationToken cancellationToken = default)
    {
        var fullPath = Path.GetFullPath(path);
        ReferenceDocumentPreference.EnsureSupportedExtension(fullPath);
        _ = File.GetAttributes(fullPath);

        await using (var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read,
                         FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.Asynchronous))
        {
            cancellationToken.ThrowIfCancellationRequested();
            _ = await stream.ReadAsync(new byte[1], cancellationToken).ConfigureAwait(false);
        }

        var directory = Path.Combine(Path.GetTempPath(), "DocxToMd", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var input = Path.Combine(directory, "reference-check.md");
            var output = Path.Combine(directory, "reference-check.docx");
            var dataDirectory = Path.Combine(directory, "pandoc-data");
            Directory.CreateDirectory(dataDirectory);
            await File.WriteAllTextAsync(input, "Reference validation.", new UTF8Encoding(false), cancellationToken)
                .ConfigureAwait(false);
            var execution = await PandocProcess.RunAsync(executable, directory,
                [
                    "--from=gfm-raw_html",
                    "--to=docx",
                    $"--data-dir={dataDirectory}",
                    $"--reference-doc={fullPath}",
                    $"--output={output}",
                    input
                ], cancellationToken).ConfigureAwait(false);
            if (execution.ExitCode != 0)
                throw new InvalidDataException(
                    $"Bundled Pandoc rejected the Reference document (exit code {execution.ExitCode}). " +
                    execution.StandardError.Trim());
            WordPackageValidator.ValidateOutput(output);
            return fullPath;
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }
}

public sealed class WordConversionResult : IDisposable
{
    internal WordConversionResult(string directory, string outputPath, string warnings)
        => (DirectoryPath, OutputPath, Warnings) = (directory, outputPath, warnings);

    public string DirectoryPath { get; }
    public string OutputPath { get; }
    public string Warnings { get; }
    public string? ProposedMarkdown { get; internal set; }

    public void Dispose()
    {
        if (Directory.Exists(DirectoryPath)) Directory.Delete(DirectoryPath, true);
    }
}

public static class MarkdownToWordConverter
{
    private static readonly MarkdownPipeline ConversionPipeline = new MarkdownPipelineBuilder()
        .UsePipeTables()
        .UseTaskLists()
        .UseAutoLinks()
        .UseEmphasisExtras()
        .UseAutoIdentifiers(AutoIdentifierOptions.GitHub)
        .DisableHtml()
        .UsePreciseSourceLocation()
        .EnableTrackTrivia()
        .Build();

    public static async Task<WordConversionResult> ConvertAsync(
        string executable, MarkdownDocument document, ReferenceDocumentPreference referencePreference,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await EnsureSourceUnchangedAsync(document, cancellationToken).ConfigureAwait(false);
        var frontmatter = Frontmatter.Parse(document.Text);
        var warnings = new List<string>();
        string? referencePath = null;
        if (frontmatter.Properties.BuiltIn.TryGetValue("template", out var templateValue) &&
            !string.IsNullOrWhiteSpace(templateValue))
        {
            var templatePath = Path.IsPathRooted(templateValue)
                ? Path.GetFullPath(templateValue)
                : Path.GetFullPath(templateValue, Path.GetDirectoryName(document.Path)!);
            bool templateExists;
            try
            {
                var attributes = File.GetAttributes(templatePath);
                if ((attributes & FileAttributes.Directory) != 0)
                    throw new UnauthorizedAccessException($"The frontmatter template is a directory: {templatePath}");
                templateExists = true;
            }
            catch (FileNotFoundException) { templateExists = false; }
            catch (DirectoryNotFoundException) { templateExists = false; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new InvalidOperationException(
                    $"The frontmatter template could not be accessed: {templatePath}", ex);
            }

            if (templateExists)
            {
                try
                {
                    referencePath = await ReferenceDocumentValidator.ValidateAsync(
                        executable, templatePath, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    throw new InvalidOperationException(
                        $"The frontmatter template could not be accessed: {templatePath}. {ex.Message}", ex);
                }
                catch (Exception ex)
                {
                    throw new InvalidOperationException(
                        $"The frontmatter template could not be used: {templatePath}. {ex.Message}", ex);
                }
            }
            else
            {
                warnings.Add($"Unresolved frontmatter template '{templateValue}'; using the configured Reference document.");
                referencePath = await referencePreference.ResolveForConversionAsync(executable, cancellationToken)
                    .ConfigureAwait(false);
            }
        }
        else
        {
            referencePath = await referencePreference.ResolveForConversionAsync(executable, cancellationToken)
                .ConfigureAwait(false);
        }

        var directory = Path.Combine(Path.GetTempPath(), "DocxToMd", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var (markdown, omittedImages) = await PrepareMarkdownAsync(document, directory, cancellationToken)
                .ConfigureAwait(false);
            var input = Path.Combine(directory, "source.md");
            var output = Path.Combine(directory, "result.docx");
            var dataDirectory = Path.Combine(directory, "pandoc-data");
            Directory.CreateDirectory(dataDirectory);
            await File.WriteAllTextAsync(input, markdown, new UTF8Encoding(false), cancellationToken)
                .ConfigureAwait(false);

            var arguments = new List<string>
            {
                "--from=gfm-raw_html",
                "--to=docx",
                "--wrap=none",
                $"--data-dir={dataDirectory}"
            };
            if (referencePath is not null) arguments.Add($"--reference-doc={referencePath}");
            arguments.Add($"--output={output}");
            arguments.Add(input);

            var execution = await PandocProcess.RunAsync(executable, directory, arguments, cancellationToken)
                .ConfigureAwait(false);
            if (execution.ExitCode != 0)
                throw new InvalidOperationException(
                    $"Bundled Pandoc failed (exit code {execution.ExitCode}). {execution.StandardError.Trim()}");
            cancellationToken.ThrowIfCancellationRequested();
            WordPackageValidator.ValidateOutput(output);
            var properties = new DocumentProperties();
            foreach (var pair in frontmatter.Properties.BuiltIn)
                properties.BuiltIn[pair.Key] = pair.Value;
            foreach (var pair in frontmatter.Properties.Custom)
                properties.Custom[pair.Key] = pair.Value;
            if (referencePath is not null)
            {
                properties.BuiltIn["template"] = referencePath;
            }
            else
                properties.BuiltIn.Remove("template");
            DocumentPropertiesPackage.Write(output, properties);
            WordPackageValidator.ValidateOutput(output);
            var warningText = string.Join(Environment.NewLine,
                new[] { execution.StandardError.Trim(), string.Join(Environment.NewLine, omittedImages),
                        string.Join(Environment.NewLine, warnings), 
                        frontmatter.DuplicateKeys.Count == 0 ? "" :
                            "Duplicate frontmatter keys were resolved: " +
                            string.Join(", ", frontmatter.DuplicateKeys) }
                    .Where(value => !string.IsNullOrWhiteSpace(value)));
            var markdownProperties = new DocumentProperties();
            foreach (var pair in frontmatter.Properties.BuiltIn)
                markdownProperties.BuiltIn[pair.Key] = pair.Value;
            foreach (var pair in frontmatter.Properties.Custom)
                markdownProperties.Custom[pair.Key] = pair.Value;
            if (referencePath is not null)
            {
                var relative = Path.GetRelativePath(Path.GetDirectoryName(document.Path)!, referencePath);
                markdownProperties.BuiltIn["template"] = relative;
            }
            var result = new WordConversionResult(directory, output, warningText)
            {
                ProposedMarkdown = Frontmatter.Merge(document.Text, markdownProperties)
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
                    $"Word conversion failed: {failure.Message} Temporary conversion data could not be removed from {directory}.",
                    new AggregateException(failure, cleanupFailure));
            }
            throw;
        }
    }

    private static async Task EnsureSourceUnchangedAsync(
        MarkdownDocument document, CancellationToken cancellationToken)
    {
        MarkdownDocument current;
        try
        {
            current = await DocumentLoader.LoadAsync(document.Path).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            throw new IOException(
                $"The opened Markdown document could not be rechecked. Reload it before converting, or cancel. {ex.Message}",
                ex);
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (!string.Equals(current.Text, document.Text, StringComparison.Ordinal))
            throw new IOException(
                "The Markdown document changed on disk after it was opened. Reload it before converting, or cancel.");
    }

    private static async Task<(string Markdown, IReadOnlyList<string> Warnings)> PrepareMarkdownAsync(
        MarkdownDocument document, string directory, CancellationToken cancellationToken)
    {
        var edits = new Dictionary<(int Start, int End), string>();
        var warnings = new List<string>();
        var stagedImages = new Dictionary<string, string>(StringComparer.Ordinal);
        var frontmatter = Frontmatter.Parse(document.Text);
        var body = frontmatter.Body;
        var parsed = Markdig.Markdown.Parse(body, ConversionPipeline);
        var imageDirectory = Path.Combine(directory, "assets");
        var imageIndex = 0;

        foreach (var link in parsed.Descendants<LinkInline>().Where(link => link.IsImage))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var url = link.GetDynamicUrl?.Invoke() ?? link.Url ?? "";
            var replacement = "data:,";
            if (document.ImageReferences.TryGetValue(url, out var resource) && resource is not null &&
                TryGetImageExtension(url, out var extension))
            {
                if (!stagedImages.TryGetValue(url, out replacement))
                {
                    Directory.CreateDirectory(imageDirectory);
                    replacement = $"assets/image-{imageIndex++:D4}{extension}";
                    var target = Path.Combine(directory, replacement.Replace('/', Path.DirectorySeparatorChar));
                    using var image = resource.OpenRead();
                    await using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                        64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
                    await image.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
                    await output.FlushAsync(cancellationToken).ConfigureAwait(false);
                    stagedImages.Add(url, replacement);
                }
            }
            else
            {
                warnings.Add($"Omitted image '{url}': only supported local images inside the Markdown document folder are embedded.");
            }

            var span = link.Reference?.UrlSpan ?? link.UrlSpan;
            if (span.Start < 0 || span.End < span.Start || span.End >= body.Length)
                throw new InvalidDataException("An image reference could not be safely restricted for conversion.");
            var key = (span.Start, span.End);
            if (edits.TryGetValue(key, out var previous) && !string.Equals(previous, replacement, StringComparison.Ordinal))
                throw new InvalidDataException("A shared Markdown image reference could not be safely restricted for conversion.");
            edits[key] = replacement;
        }

        var markdown = body;
        foreach (var edit in edits.OrderByDescending(item => item.Key.Start))
            markdown = markdown.Remove(edit.Key.Start, edit.Key.End - edit.Key.Start + 1)
                .Insert(edit.Key.Start, edit.Value);
        return (markdown, warnings.Distinct(StringComparer.Ordinal).ToArray());
    }

    private static bool TryGetImageExtension(string url, out string extension)
    {
        try
        {
            var path = Uri.UnescapeDataString(url.Split('?', '#')[0]);
            extension = Path.GetExtension(path).ToLowerInvariant();
            return extension is ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp" or ".bmp";
        }
        catch (UriFormatException)
        {
            extension = "";
            return false;
        }
    }
}

public sealed class WordOutputSnapshot
{
    internal WordOutputSnapshot(string path, WordOutputFileState state) => (Path, State) = (path, state);
    internal string Path { get; }
    internal WordOutputFileState State { get; }
    public bool Exists => State.Exists;
}

internal readonly record struct WordOutputFileState(bool Exists, long Length, long LastWriteTicks, string? Hash);

public static class WordResultSaver
{
    public static Task<string?> SaveAsync(
        string sourceDocx, string markdownSource, string destination, WordOutputSnapshot expectedSnapshot,
        string originalMarkdown, string updatedMarkdown, CancellationToken cancellationToken = default)
        => SaveCoreAsync(sourceDocx, markdownSource, destination, expectedSnapshot,
            originalMarkdown, updatedMarkdown, cancellationToken);

    public static async Task<WordOutputSnapshot> CaptureSnapshotAsync(
        string destination, CancellationToken cancellationToken = default)
    {
        var fullPath = Path.GetFullPath(destination);
        var directory = Path.GetDirectoryName(fullPath)!;
        if (!Directory.Exists(directory))
            throw new DirectoryNotFoundException($"The destination folder is unavailable: {directory}");
        RejectReparsePoints(fullPath);
        return new WordOutputSnapshot(fullPath,
            await CaptureFileStateAsync(fullPath, cancellationToken).ConfigureAwait(false));
    }

    public static Task<string?> SaveAsync(
        string sourceDocx, string markdownSource, string destination, WordOutputSnapshot expectedSnapshot,
        CancellationToken cancellationToken = default)
        => SaveCoreAsync(sourceDocx, markdownSource, destination, expectedSnapshot, null, null, cancellationToken);

    private static async Task<string?> SaveCoreAsync(
        string sourceDocx, string markdownSource, string destination, WordOutputSnapshot expectedSnapshot,
        string? originalMarkdown, string? updatedMarkdown, CancellationToken cancellationToken)
    {
        sourceDocx = Path.GetFullPath(sourceDocx);
        markdownSource = Path.GetFullPath(markdownSource);
        destination = Path.GetFullPath(destination);
        if (string.Equals(destination, markdownSource, StringComparison.OrdinalIgnoreCase))
            throw new IOException("The Markdown document cannot be used as the Word result destination.");
        if (!string.Equals(destination, expectedSnapshot.Path, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("The saved output does not match the confirmed destination.", nameof(expectedSnapshot));
        if (!string.Equals(Path.GetExtension(destination), ".docx", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("The Word result destination must use the .docx extension.", nameof(destination));

        WordPackageValidator.ValidateOutput(sourceDocx);
        var destinationDirectory = Path.GetDirectoryName(destination)!;
        if (!Directory.Exists(destinationDirectory))
            throw new DirectoryNotFoundException($"The destination folder is unavailable: {destinationDirectory}");

        var staged = Path.Combine(destinationDirectory, $".docxtomd-word-{Guid.NewGuid():N}.tmp");
        var backup = Path.Combine(destinationDirectory, $".docxtomd-word-{Guid.NewGuid():N}.bak");
        var backupMoved = false;
        var installed = false;
        WordOutputFileState stagedState = default;
        var markdownStaged = Path.Combine(Path.GetDirectoryName(markdownSource)!,
            $".docxtomd-markdown-{Guid.NewGuid():N}.tmp");
        var markdownBackup = Path.Combine(Path.GetDirectoryName(markdownSource)!,
            $".docxtomd-markdown-{Guid.NewGuid():N}.bak");
        byte[]? originalBytes = null;
        var markdownBackupMoved = false;
        var markdownInstalled = false;
        WordOutputFileState markdownStagedState = default;
        Exception? failure = null;
        var cleanupWarnings = new List<string>();
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            await CopyAndFlushAsync(sourceDocx, staged, cancellationToken).ConfigureAwait(false);
            stagedState = await CaptureFileStateAsync(staged, cancellationToken).ConfigureAwait(false);
            WordPackageValidator.ValidateOutput(staged);

            if (originalMarkdown is not null)
            {
                originalBytes = await File.ReadAllBytesAsync(markdownSource, cancellationToken).ConfigureAwait(false);
                if (!string.Equals(DecodeMarkdown(originalBytes), originalMarkdown, StringComparison.Ordinal))
                    throw new IOException("The Markdown document changed on disk after it was opened. Reload it before converting, or cancel.");
                if (!string.Equals(originalMarkdown, updatedMarkdown, StringComparison.Ordinal))
                {
                    await WriteMarkdownPreservingEncodingAsync(markdownStaged, updatedMarkdown!, originalBytes, cancellationToken)
                        .ConfigureAwait(false);
                    markdownStagedState = await CaptureFileStateAsync(markdownStaged, cancellationToken).ConfigureAwait(false);
                }
            }

            var current = await CaptureFileStateAsync(destination, cancellationToken).ConfigureAwait(false);
            if (current != expectedSnapshot.State)
                throw new OutputChangedException([destination]);
            RejectReparsePoints(destination);

            if (originalBytes is not null &&
                !(await File.ReadAllBytesAsync(markdownSource, cancellationToken).ConfigureAwait(false)).SequenceEqual(originalBytes))
                throw new IOException("The Markdown document changed on disk after it was opened. Reload it before converting, or cancel.");

            if (current.Exists)
            {
                File.Move(destination, backup);
                backupMoved = true;
                var moved = await CaptureFileStateAsync(backup, cancellationToken).ConfigureAwait(false);
                if (moved != expectedSnapshot.State)
                    throw new OutputChangedException([destination]);
            }

            cancellationToken.ThrowIfCancellationRequested();
            File.Move(staged, destination);
            installed = true;
            if (originalBytes is not null)
            {
                if (!(await File.ReadAllBytesAsync(markdownSource, cancellationToken).ConfigureAwait(false)).SequenceEqual(originalBytes))
                    throw new IOException("The Markdown document changed on disk after it was opened. Reload it before converting, or cancel.");
                if (markdownStagedState.Exists)
                {
                    File.Move(markdownSource, markdownBackup);
                    markdownBackupMoved = true;
                    if (!(await File.ReadAllBytesAsync(markdownBackup, cancellationToken).ConfigureAwait(false)).SequenceEqual(originalBytes))
                        throw new IOException("The Markdown document changed on disk after it was opened. Reload it before converting, or cancel.");
                    cancellationToken.ThrowIfCancellationRequested();
                    File.Move(markdownStaged, markdownSource);
                    markdownInstalled = true;
                }
            }
            cancellationToken.ThrowIfCancellationRequested();
        }
        catch (Exception ex) { failure = ex; }

        if (failure is not null)
        {
            var recoveryIssues = new List<string>();
            if (markdownInstalled)
            {
                try
                {
                    var current = await CaptureFileStateAsync(markdownSource, CancellationToken.None).ConfigureAwait(false);
                    if (current == markdownStagedState) File.Delete(markdownSource);
                    else recoveryIssues.Add($"{markdownSource} changed after replacement and was left in place");
                }
                catch (Exception ex) { recoveryIssues.Add($"{markdownSource} could not be removed ({ex.Message})"); }
            }
            if (markdownBackupMoved)
            {
                try
                {
                    if (File.Exists(markdownSource) || Directory.Exists(markdownSource))
                        recoveryIssues.Add($"{markdownSource} now exists, so the original remains at {markdownBackup}");
                    else File.Move(markdownBackup, markdownSource);
                }
                catch (Exception ex) { recoveryIssues.Add($"{markdownSource} could not be restored ({ex.Message}); backup: {markdownBackup}"); }
            }
            if (installed)
            {
                try
                {
                    var current = await CaptureFileStateAsync(destination, CancellationToken.None).ConfigureAwait(false);
                    if (current == stagedState) File.Delete(destination);
                    else recoveryIssues.Add($"{destination} changed after replacement and was left in place");
                }
                catch (Exception ex) { recoveryIssues.Add($"{destination} could not be removed ({ex.Message})"); }
            }
            if (backupMoved)
            {
                try
                {
                    if (File.Exists(destination) || Directory.Exists(destination))
                        recoveryIssues.Add($"{destination} now exists, so the original remains at {backup}");
                    else File.Move(backup, destination);
                }
                catch (Exception ex) { recoveryIssues.Add($"{destination} could not be restored ({ex.Message}); backup: {backup}"); }
            }
            TryDelete(staged, cleanupWarnings);
            TryDelete(markdownStaged, cleanupWarnings);
            if (!backupMoved) TryDelete(backup, cleanupWarnings);
            if (!markdownBackupMoved) TryDelete(markdownBackup, cleanupWarnings);
            if (recoveryIssues.Count > 0)
                throw new IOException(
                    $"{failure.Message} Recovery was incomplete. Output that may have changed: " +
                    $"{string.Join("; ", recoveryIssues)}.",
                    new AggregateException(failure));
            if (cleanupWarnings.Count > 0)
                throw new IOException(
                    $"{failure.Message} Temporary output could not be removed: {string.Join("; ", cleanupWarnings)}.",
                    failure);
            ExceptionDispatchInfo.Capture(failure).Throw();
        }

        if (backupMoved) TryDelete(backup, cleanupWarnings);
        if (markdownBackupMoved) TryDelete(markdownBackup, cleanupWarnings);
        TryDelete(staged, cleanupWarnings);
        TryDelete(markdownStaged, cleanupWarnings);
        return cleanupWarnings.Count == 0
            ? null
            : $"The Word result was saved, but temporary output could not be removed: {string.Join("; ", cleanupWarnings)}.";
    }

    private static async Task WriteMarkdownPreservingEncodingAsync(
        string path, string text, byte[] original, CancellationToken cancellationToken)
    {
        Encoding encoding;
        if (original.AsSpan().StartsWith(new byte[] { 0xff, 0xfe, 0x00, 0x00 }))
            encoding = new UTF32Encoding(false, true, true);
        else if (original.AsSpan().StartsWith(new byte[] { 0x00, 0x00, 0xfe, 0xff }))
            encoding = new UTF32Encoding(true, true, true);
        else if (original.AsSpan().StartsWith(new byte[] { 0xef, 0xbb, 0xbf }))
            encoding = new UTF8Encoding(true, true);
        else if (original.AsSpan().StartsWith(new byte[] { 0xff, 0xfe }))
            encoding = new UnicodeEncoding(false, true, true);
        else if (original.AsSpan().StartsWith(new byte[] { 0xfe, 0xff }))
            encoding = new UnicodeEncoding(true, true, true);
        else
            encoding = new UTF8Encoding(false, true);
        await File.WriteAllTextAsync(path, text, encoding, cancellationToken).ConfigureAwait(false);
    }

    private static string DecodeMarkdown(byte[] bytes)
    {
        Encoding encoding;
        var offset = 0;
        if (bytes.AsSpan().StartsWith(new byte[] { 0xff, 0xfe, 0x00, 0x00 }))
            (encoding, offset) = (new UTF32Encoding(false, true, true), 4);
        else if (bytes.AsSpan().StartsWith(new byte[] { 0x00, 0x00, 0xfe, 0xff }))
            (encoding, offset) = (new UTF32Encoding(true, true, true), 4);
        else if (bytes.AsSpan().StartsWith(new byte[] { 0xef, 0xbb, 0xbf }))
            (encoding, offset) = (new UTF8Encoding(false, true), 3);
        else if (bytes.AsSpan().StartsWith(new byte[] { 0xff, 0xfe }))
            (encoding, offset) = (new UnicodeEncoding(false, true, true), 2);
        else if (bytes.AsSpan().StartsWith(new byte[] { 0xfe, 0xff }))
            (encoding, offset) = (new UnicodeEncoding(true, true, true), 2);
        else encoding = new UTF8Encoding(false, true);
        return encoding.GetString(bytes, offset, bytes.Length - offset);
    }

    private static async Task CopyAndFlushAsync(string source, string destination, CancellationToken cancellationToken)
    {
        await using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read,
            128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        await using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        await input.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
        await output.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task<WordOutputFileState> CaptureFileStateAsync(
        string path, CancellationToken cancellationToken)
    {
        FileAttributes attributes;
        try { attributes = File.GetAttributes(path); }
        catch (FileNotFoundException) { return default; }
        catch (DirectoryNotFoundException) { return default; }
        if ((attributes & FileAttributes.Directory) != 0)
            throw new IOException($"A folder occupies the Word result path: {path}");
        if ((attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException($"The Word result path is a filesystem link: {path}");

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
        return new WordOutputFileState(true, length, writeTime.Ticks, hash);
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
                    throw new IOException($"The Word result path contains a filesystem link: {current}");
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
    }

    private static void TryDelete(string path, ICollection<string> failures)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            failures.Add($"{path} ({ex.Message})");
        }
    }
}

internal static class WordPackageValidator
{
    private const string DocumentContentType =
        "application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml";
    private static readonly XNamespace ContentTypesNamespace =
        "http://schemas.openxmlformats.org/package/2006/content-types";

    public static void ValidateOutput(string path)
    {
        using var archive = ZipFile.OpenRead(path);
        var contentTypesEntry = archive.GetEntry("[Content_Types].xml")
            ?? throw new InvalidDataException("Pandoc did not produce a valid Word package.");
        var contentTypes = XDocument.Load(contentTypesEntry.Open());
        var documentType = contentTypes.Root?.Elements(ContentTypesNamespace + "Override")
            .FirstOrDefault(element => (string?)element.Attribute("PartName") == "/word/document.xml")
            ?.Attribute("ContentType")?.Value;
        if (documentType != DocumentContentType ||
            archive.GetEntry("word/document.xml") is null ||
            archive.Entries.Any(entry => entry.FullName.Contains("vbaProject", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("The Word result is not a standard macro-free .docx document.");
    }
}

internal sealed record PandocExecutionResult(int ExitCode, string StandardOutput, string StandardError);

internal static class PandocProcess
{
    public static async Task<PandocExecutionResult> RunAsync(
        string executable, string workingDirectory, IEnumerable<string> arguments,
        CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(executable)
        {
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Bundled Pandoc could not be started.");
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
        return new PandocExecutionResult(process.ExitCode,
            await output.ConfigureAwait(false), await error.ConfigureAwait(false));
    }
}
