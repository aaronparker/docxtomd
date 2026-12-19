using DocxToMd.Core;

namespace DocxToMd.Tests;

public sealed class ConversionDiagnosticsTests
{
    [Theory]
    [InlineData(ConversionAttemptOutcome.Failed, null, null, true)]
    [InlineData(ConversionAttemptOutcome.Cancelled, null, null, true)]
    [InlineData(ConversionAttemptOutcome.Succeeded, "A warning.", null, true)]
    [InlineData(ConversionAttemptOutcome.Succeeded, null, "An error.", true)]
    [InlineData(ConversionAttemptOutcome.Succeeded, null, null, false)]
    [InlineData(ConversionAttemptOutcome.NotSaved, null, null, false)]
    public void NotableDiagnosticsAreOfferedOnlyWhenPresent(
        ConversionAttemptOutcome outcome, string? warnings, string? error, bool expected)
    {
        var report = new ConversionDiagnostics("source.docx", "Word to Markdown", "1.0");
        report.Complete(outcome, warnings: warnings, error: error);

        Assert.Equal(expected, report.HasNotableDiagnostics);
    }

    [Fact]
    public void PreviewFailureIsNotableEvenWhenConversionSucceededWithoutWarnings()
    {
        var report = new ConversionDiagnostics("source.docx", "Word to Markdown", "1.0");
        report.Complete(ConversionAttemptOutcome.Succeeded);
        report.PreviewUnavailable = "Formatted preview display failed.";

        Assert.True(report.HasNotableDiagnostics);
    }

    [Fact]
    public void ReportRedactsProfileAndWithholdsUntrustedDiagnosticContent()
    {
        var report = new ConversionDiagnostics(@"C:\Users\Alice\source.docx", "Word to Markdown", "1.0");
        report.PandocVersion = "3.14";
        report.PreviewUnavailable = "Markdown preview generation failed.";
        report.Complete(ConversionAttemptOutcome.Succeeded, @"c:\users\alice\out.md",
            "The table of contents entry \"private text\" has no usable heading target.\nOmitted image 'https://name:password@example.com/?token=abc'");
        var text = report.Compose(@"C:\Users\Alice");
        Assert.Contains(@"%USERPROFILE%\source.docx", text);
        Assert.Contains(@"%USERPROFILE%\out.md", text);
        Assert.Contains("entry has no usable heading target", text);
        Assert.Contains("image was omitted", text);
        Assert.Contains("Preview:\r\nUnavailable:", text);
        Assert.DoesNotContain("private text", text);
        Assert.DoesNotContain("password", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("token=abc", text);
        Assert.Matches(@"Timestamp: \d{4}-\d\d-\d\d \d\d:\d\d:\d\d [+-]\d\d:\d\d", text);
    }

    [Theory]
    [InlineData(ConversionAttemptOutcome.Cancelled, "Cancelled")]
    [InlineData(ConversionAttemptOutcome.Failed, "Failed")]
    [InlineData(ConversionAttemptOutcome.NotSaved, "Not saved")]
    public void UnsuccessfulAttemptsNeverReportAProspectiveDestination(ConversionAttemptOutcome outcome, string label)
    {
        var report = new ConversionDiagnostics("source.docx", "Word to Markdown", "");
        report.Complete(outcome, error: "secret document content");
        var text = report.Compose(null);
        Assert.Contains("Outcome: " + label, text);
        Assert.Contains("Destination: Not saved / Unavailable", text);
        Assert.Contains("Pandoc version: Unavailable", text);
        Assert.DoesNotContain("future.md", text);
        Assert.DoesNotContain("secret document content", text);
    }

    [Fact]
    public void FailedPostSaveOperationStillReportsCommittedDestination()
    {
        var report = new ConversionDiagnostics("source", "Word to Markdown", "1");
        report.Complete(ConversionAttemptOutcome.Succeeded, "saved.md");
        report.Complete(ConversionAttemptOutcome.Failed, report.Destination, error: "cleanup failed");
        Assert.Contains("Destination: saved.md", report.Compose(null));
    }

    [Fact]
    public void RedactionRespectsProfileBoundaryAndForwardSlashPaths()
    {
        Assert.Equal(@"C:\Users\Alice2\file", ConversionDiagnostics.RedactPath(@"C:\Users\Alice2\file", @"C:\Users\Alice"));
        Assert.Equal("%USERPROFILE%/file", ConversionDiagnostics.RedactPath("c:/users/alice/file", @"C:\Users\Alice"));
    }

    [Fact]
    public void ReportPreservesSafeWarningAndPandocExitCode()
    {
        var report = new ConversionDiagnostics("source", "Markdown to Word", "1");
        report.Complete(ConversionAttemptOutcome.Failed,
            warnings: "A Word table of contents has skipped hierarchy levels.",
            error: "Pandoc failed (exit code 42). private document excerpt");
        var text = report.Compose(null);
        Assert.Contains("A Word table of contents has skipped hierarchy levels.", text);
        Assert.Contains("Pandoc failed (exit code 42)", text);
        Assert.DoesNotContain("private document excerpt", text);
    }
}
