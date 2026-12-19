using System.Text;
using System.Text.RegularExpressions;

namespace DocxToMd.Core;

public enum ConversionAttemptOutcome { InProgress, Succeeded, Failed, Cancelled, NotSaved }

// Only explicitly supplied conversion metadata is recorded; document text is never an input.
public sealed class ConversionDiagnostics(string source, string direction, string appVersion)
{
    public string Source { get; } = source;
    public string Direction { get; } = direction;
    public string AppVersion { get; } = appVersion;
    public DateTimeOffset Timestamp { get; } = DateTimeOffset.Now;
    public string? PandocVersion { get; set; }
    public ConversionAttemptOutcome Outcome { get; private set; } = ConversionAttemptOutcome.InProgress;
    public string? Destination { get; private set; }
    public string? Warnings { get; private set; }
    public string? Error { get; private set; }
    public string? PreviewUnavailable { get; set; }
    public bool IsComplete => Outcome != ConversionAttemptOutcome.InProgress;
    public bool HasNotableDiagnostics => IsComplete &&
        (Outcome is ConversionAttemptOutcome.Failed or ConversionAttemptOutcome.Cancelled
            || !string.IsNullOrWhiteSpace(Warnings)
            || !string.IsNullOrWhiteSpace(Error)
            || !string.IsNullOrWhiteSpace(PreviewUnavailable));

    public void Complete(ConversionAttemptOutcome outcome, string? destination = null,
        string? warnings = null, string? error = null)
    {
        if (outcome == ConversionAttemptOutcome.InProgress) throw new ArgumentException("An attempt must have an outcome.", nameof(outcome));
        Outcome = outcome;
        // Callers supply a destination only after the save has actually committed.
        Destination = destination;
        Warnings = warnings;
        Error = error;
    }

    public string Compose(string? profileRoot)
    {
        var report = new StringBuilder();
        report.AppendLine("Conversion diagnostics");
        report.AppendLine("======================");
        report.AppendLine($"Timestamp: {Timestamp:yyyy-MM-dd HH:mm:ss zzz}");
        report.AppendLine($"Direction: {Direction}");
        report.AppendLine($"Outcome: {Outcome switch { ConversionAttemptOutcome.NotSaved => "Not saved", _ => Outcome.ToString() }}");
        report.AppendLine($"Source: {RedactPath(Source, profileRoot)}");
        report.AppendLine($"Destination: {(Destination is null ? "Not saved / Unavailable" : RedactPath(Destination, profileRoot))}");
        report.AppendLine($"App version: {Value(AppVersion)}");
        report.AppendLine($"Pandoc version: {Value(PandocVersion)}");
        report.AppendLine();
        report.AppendLine("Warnings:");
        report.AppendLine(SafeMessages(Warnings, false));
        report.AppendLine();
        report.AppendLine("Errors:");
        report.AppendLine(SafeMessages(Error, true));
        report.AppendLine();
        report.AppendLine("Preview:");
        report.AppendLine(PreviewUnavailable is null ? "No preview failure reported." : "Unavailable: " + PreviewUnavailable);
        return report.ToString();
    }

    private static string Value(string? value) => string.IsNullOrWhiteSpace(value) ? "Unavailable" : value;

    public static string RedactPath(string? value, string? profileRoot)
    {
        if (string.IsNullOrWhiteSpace(value)) return "Unavailable";
        if (!string.IsNullOrWhiteSpace(profileRoot))
        {
            var root = profileRoot.TrimEnd('\\', '/');
            value = Regex.Replace(value, Regex.Escape(root) + @"(?=$|[\\/\s\.,;:'"")\]])",
                _ => "%USERPROFILE%", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            var alternate = root.Replace('\\', '/');
            if (alternate != root)
                value = Regex.Replace(value, Regex.Escape(alternate) + @"(?=$|[\\/\s\.,;:'"")\]])",
                    _ => "%USERPROFILE%", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }
        // Paths may themselves be URLs or contain credential-like parameters.
        value = Regex.Replace(value, @"(?i)(https?://)[^/@\s]+@", "$1[redacted]@");
        return Regex.Replace(value, @"(?i)([?&](?:token|key|password|secret|signature|sig)=)[^&#\s]+", "$1[redacted]");
    }

    // Pandoc and exception messages can contain document excerpts, URLs, credentials or
    // user-authored titles. Export only known, fixed messages and safe classifications.
    private static string SafeMessages(string? text, bool error)
    {
        if (string.IsNullOrWhiteSpace(text)) return "None reported.";
        var safe = new HashSet<string>();
        foreach (var line in text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (line is "A Word table of contents has no saved entries to convert."
                or "A Word table of contents could not be converted because its field structure is unsupported."
                or "A Word table of contents has skipped hierarchy levels.")
                safe.Add(line);
            else if (line.StartsWith("The table of contents entry ", StringComparison.Ordinal))
                safe.Add("A table of contents entry has no usable heading target (entry withheld).");
            else if (line.StartsWith("A floating ", StringComparison.Ordinal) || line.StartsWith("A table inside a floating ", StringComparison.Ordinal))
                safe.Add("A floating object could not be fully preserved (details withheld).");
            else if (line.StartsWith("Omitted image ", StringComparison.Ordinal))
                safe.Add("An image was omitted (reference withheld).");
            else if (line is "The source document is unavailable. Select it again and retry."
                or "The source document is not a valid DOCX file."
                or "Pandoc could not be started."
                or "The Markdown document changed on disk after it was opened. Reload it before converting, or cancel."
                or "The bundled Pandoc executable is missing.")
                safe.Add(line);
            else if (Regex.Match(line, @"(?:Bundled )?Pandoc failed \(exit code \d+\)", RegexOptions.CultureInvariant) is { Success: true } match)
                safe.Add(match.Value + ". Additional details withheld.");
            else
                safe.Add(error ? "Conversion error details withheld to protect document content and credentials."
                    : "Additional warning details withheld to protect document content and credentials.");
        }
        return string.Join(Environment.NewLine, safe);
    }
}
