using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using DocxToMd.Core;

namespace DocxToMd.Tests;

public sealed class MarkdownToWordTests : IDisposable
{
    private static readonly XNamespace WordNamespace =
        "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private static readonly XNamespace ContentTypesNamespace =
        "http://schemas.openxmlformats.org/package/2006/content-types";
    private static readonly XNamespace RelationshipsNamespace =
        "http://schemas.openxmlformats.org/package/2006/relationships";
    private readonly string root = Path.Combine(Path.GetTempPath(), "docxtomd-md-to-word-test-" + Guid.NewGuid());
    private static readonly Lazy<string> BundledPandoc = new(ExtractPandoc);
    private string pandoc => BundledPandoc.Value;

    public MarkdownToWordTests()
    {
        Directory.CreateDirectory(root);
    }

    private static string ExtractPandoc()
    {
        var executable = Path.Combine(AppContext.BaseDirectory, "pandoc-test.exe");
        if (File.Exists(executable)) return executable;
        var archivePath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..",
            "DocxToMd", "Dependencies", "Pandoc", "pandoc.zip"));
        using var archive = ZipFile.OpenRead(archivePath);
        archive.GetEntry("pandoc-3.14/pandoc.exe")!.ExtractToFile(executable);
        File.SetAttributes(executable, FileAttributes.Normal);
        return executable;
    }

    [Theory]
    [InlineData(false, false, false, false, false, false)]
    [InlineData(true, false, false, false, true, false)]
    [InlineData(false, true, false, false, false, true)]
    [InlineData(false, true, true, false, false, false)]
    [InlineData(true, true, false, false, true, false)]
    [InlineData(true, false, false, true, false, false)]
    public void ConversionAvailabilityMatchesWorkspaceMode(
        bool hasWordSource, bool openedMarkdown, bool editableResult, bool busy,
        bool toMarkdown, bool toWord)
    {
        var availability = ConversionEligibility.GetAvailability(hasWordSource, openedMarkdown, editableResult, busy);
        Assert.Equal(toMarkdown, availability.ToMarkdown);
        Assert.Equal(toWord, availability.ToWord);
    }

    [Fact]
    public async Task ReferenceSelectionValidatesBeforeChangingAndResetRestoresDefault()
    {
        var preference = new ReferenceDocumentPreference(Path.Combine(root, "appdata"));
        var valid = await CreateReferenceAsync(".docx");
        await preference.SelectAsync(pandoc, valid);
        Assert.Equal(Path.GetFullPath(valid), preference.CustomPath);
        Assert.Equal(Path.GetFullPath(valid), preference.EffectivePath);

        var invalid = Path.Combine(root, "invalid.docx");
        await File.WriteAllTextAsync(invalid, "not a Word package");
        await Assert.ThrowsAnyAsync<Exception>(() => preference.SelectAsync(pandoc, invalid));
        Assert.Equal(Path.GetFullPath(valid), preference.CustomPath);

        preference.Reset();
        Assert.Null(preference.CustomPath);
        Assert.Equal(Path.Combine(root, "appdata", "Microsoft", "Templates", "Normal.dotm"),
            preference.EffectivePath);
    }

    [Fact]
    public async Task MissingDefaultUsesBuiltInFormattingButMissingCustomReferenceFails()
    {
        var preference = new ReferenceDocumentPreference(Path.Combine(root, "appdata"));
        Assert.False(File.Exists(preference.DefaultPath));
        Assert.Null(await preference.ResolveForConversionAsync(pandoc));

        var missingCustom = new ReferenceDocumentPreference(
            Path.Combine(root, "appdata"), Path.Combine(root, "missing.docx"));
        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => missingCustom.ResolveForConversionAsync(pandoc));
        Assert.Contains("selected Reference document", error.Message);

        Directory.CreateDirectory(Path.GetDirectoryName(preference.DefaultPath)!);
        await File.WriteAllTextAsync(preference.DefaultPath, "unusable default");
        error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => preference.ResolveForConversionAsync(pandoc));
        Assert.Contains("default Reference document", error.Message);
    }

    [Fact]
    public async Task MissingFrontmatterTemplateFallsBackToConfiguredReference()
    {
        var markdownPath = Path.Combine(root, "missing-template.md");
        await File.WriteAllTextAsync(markdownPath, """
            ---
            title: Missing template
            template: missing-reference.docx
            ---
            Body text.
            """);
        var document = await DocumentLoader.LoadAsync(markdownPath);
        var preference = new ReferenceDocumentPreference(
            Path.Combine(root, "missing-appdata"), Path.Combine(root, "missing-configured.docx"));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => MarkdownToWordConverter.ConvertAsync("unused", document, preference));

        Assert.Contains("selected Reference document", error.Message);
    }

    [Fact]
    public async Task UnusableFrontmatterTemplateIsReportedAsAnAccessFailure()
    {
        var templateDirectory = Path.Combine(root, "blocked-template.docx");
        Directory.CreateDirectory(templateDirectory);
        var markdownPath = Path.Combine(root, "blocked-template.md");
        await File.WriteAllTextAsync(markdownPath, $$"""
            ---
            template: {{templateDirectory}}
            ---
            Body text.
            """);
        var document = await DocumentLoader.LoadAsync(markdownPath);
        var preference = new ReferenceDocumentPreference(Path.Combine(root, "missing-appdata"));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => MarkdownToWordConverter.ConvertAsync("unused", document, preference));

        Assert.Contains("frontmatter template could not be accessed", error.Message);
        Assert.DoesNotContain("Unresolved frontmatter template", error.Message);
    }

    [Fact]
    public async Task LockedFrontmatterTemplateDoesNotFallBack()
    {
        var template = Path.Combine(root, "locked.docx");
        await File.WriteAllTextAsync(template, "locked");
        var markdownPath = Path.Combine(root, "locked.md");
        await File.WriteAllTextAsync(markdownPath, "---\ntemplate: locked.docx\n---\nBody text.");
        var document = await DocumentLoader.LoadAsync(markdownPath);
        var preference = new ReferenceDocumentPreference(Path.Combine(root, "missing-appdata"));
        using var locked = new FileStream(template, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => MarkdownToWordConverter.ConvertAsync("unused", document, preference));

        Assert.Contains("frontmatter template could not be accessed", error.Message);
        Assert.IsAssignableFrom<IOException>(error.InnerException);
    }

    [Theory]
    [InlineData(".docx")]
    [InlineData(".docm")]
    [InlineData(".dotm")]
    [InlineData(".dotx")]
    public async Task BundledPandocUsesReferenceFormattingWithoutCopyingBodyOrMacros(string extension)
    {
        var reference = await CreateReferenceAsync(extension);
        var markdownPath = Path.Combine(root, "formatting.md");
        var sourceText = "# Converted heading\n\nParagraph from Markdown.";
        await File.WriteAllTextAsync(markdownPath, sourceText, new UTF8Encoding(false));
        var originalBytes = await File.ReadAllBytesAsync(markdownPath);
        var document = await DocumentLoader.LoadAsync(markdownPath);
        var preference = new ReferenceDocumentPreference(Path.Combine(root, "appdata"), reference);

        using var result = await MarkdownToWordConverter.ConvertAsync(pandoc, document, preference);
        using var output = ZipFile.OpenRead(result.OutputPath);
        var styles = await ReadEntryAsync(output, "word/styles.xml");
        var documentXml = await ReadEntryAsync(output, "word/document.xml");
        var contentTypes = await ReadEntryAsync(output, "[Content_Types].xml");

        Assert.Contains("FF0011", styles);
        Assert.Contains("w:top=\"1234\"", documentXml);
        Assert.Contains("w:left=\"4567\"", documentXml);
        Assert.DoesNotContain("REFERENCE_BODY_SENTINEL", documentXml);
        Assert.DoesNotContain("vbaProject", string.Join('\n', output.Entries.Select(entry => entry.FullName)));
        Assert.DoesNotContain("macroEnabled", contentTypes, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Converted heading", documentXml);
        Assert.Equal(originalBytes, await File.ReadAllBytesAsync(markdownPath));
    }

    [Fact]
    public async Task MissingDefaultIgnoresUnrelatedPandocReferenceAndRawHtml()
    {
        var userData = Path.Combine(root, "user-pandoc-data");
        Directory.CreateDirectory(userData);
        var unrelatedReference = await CreateReferenceAsync(".docx");
        File.Copy(unrelatedReference, Path.Combine(userData, "reference.docx"));
        var previousDataDirectory = Environment.GetEnvironmentVariable("PANDOC_DATA_DIR");
        Environment.SetEnvironmentVariable("PANDOC_DATA_DIR", userData);
        try
        {
            var path = Path.Combine(root, "no-default.md");
            await File.WriteAllTextAsync(path, "# Built in\n\n<script>not active markup</script>");
            var document = await DocumentLoader.LoadAsync(path);
            var preference = new ReferenceDocumentPreference(Path.Combine(root, "missing-appdata"));
            using var result = await MarkdownToWordConverter.ConvertAsync(pandoc, document, preference);
            using var output = ZipFile.OpenRead(result.OutputPath);
            var styles = await ReadEntryAsync(output, "word/styles.xml");
            var documentXml = await ReadEntryAsync(output, "word/document.xml");
            Assert.DoesNotContain("FF0011", styles);
            Assert.DoesNotContain("<script", documentXml, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("not active markup", documentXml);
        }
        finally
        {
            Environment.SetEnvironmentVariable("PANDOC_DATA_DIR", previousDataDirectory);
        }
    }

    [Fact]
    public async Task OnlyPreviewSupportedImagesInsideMarkdownTreeAreEmbedded()
    {
        var markdownDirectory = Path.Combine(root, "markdown");
        var outsideDirectory = Path.Combine(root, "outside");
        Directory.CreateDirectory(Path.Combine(markdownDirectory, "images"));
        Directory.CreateDirectory(outsideDirectory);
        var image = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+/AAAAAElFTkSuQmCC");
        await File.WriteAllBytesAsync(Path.Combine(markdownDirectory, "images", "inside.png"), image);
        await File.WriteAllBytesAsync(Path.Combine(outsideDirectory, "secret.png"), image);
        await File.WriteAllTextAsync(Path.Combine(markdownDirectory, "unsupported.svg"), "<svg/>");
        var markdownPath = Path.Combine(markdownDirectory, "images.md");
        await File.WriteAllTextAsync(markdownPath, """
            ![inside](images/inside.png)
            ![outside](../outside/secret.png)
            ![remote](https://example.invalid/remote.png)
            ![unsupported](unsupported.svg)
            """);
        var document = await DocumentLoader.LoadAsync(markdownPath);
        var preference = new ReferenceDocumentPreference(Path.Combine(root, "appdata"));

        using var result = await MarkdownToWordConverter.ConvertAsync(pandoc, document, preference);
        using var output = ZipFile.OpenRead(result.OutputPath);
        Assert.Single(output.Entries, entry => entry.FullName.StartsWith("word/media/", StringComparison.Ordinal));
        Assert.Contains("Omitted image '../outside/secret.png'", result.Warnings);
        Assert.Contains("Omitted image 'https://example.invalid/remote.png'", result.Warnings);
        Assert.Contains("Omitted image 'unsupported.svg'", result.Warnings);
    }

    [Fact]
    public async Task ChangedMarkdownRequiresReloadBeforeConversion()
    {
        var path = Path.Combine(root, "changed.md");
        await File.WriteAllTextAsync(path, "Original content.");
        var document = await DocumentLoader.LoadAsync(path);
        await File.WriteAllTextAsync(path, "Changed externally.");
        var preference = new ReferenceDocumentPreference(Path.Combine(root, "appdata"));

        var error = await Assert.ThrowsAsync<IOException>(
            () => MarkdownToWordConverter.ConvertAsync(pandoc, document, preference));
        Assert.Contains("changed on disk", error.Message);
        Assert.Equal("Changed externally.", await File.ReadAllTextAsync(path));
    }

    [Fact]
    public async Task CancellationPreservesDestinationAndConfirmedOverwriteReplacesIt()
    {
        var markdownPath = Path.Combine(root, "save.md");
        await File.WriteAllTextAsync(markdownPath, "Save this Markdown.");
        var document = await DocumentLoader.LoadAsync(markdownPath);
        var preference = new ReferenceDocumentPreference(Path.Combine(root, "appdata"));
        using var result = await MarkdownToWordConverter.ConvertAsync(pandoc, document, preference);
        var destination = Path.Combine(root, "save.docx");
        var original = Encoding.UTF8.GetBytes("Existing destination");
        await File.WriteAllBytesAsync(destination, original);
        var snapshot = await WordResultSaver.CaptureSnapshotAsync(destination);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => WordResultSaver.SaveAsync(
            result.OutputPath, markdownPath, destination, snapshot, cancellation.Token));
        Assert.Equal(original, await File.ReadAllBytesAsync(destination));
        Assert.Empty(Directory.GetFiles(root, ".docxtomd-word-*"));

        snapshot = await WordResultSaver.CaptureSnapshotAsync(destination);
        var warning = await WordResultSaver.SaveAsync(result.OutputPath, markdownPath, destination, snapshot);
        Assert.Null(warning);
        using var saved = ZipFile.OpenRead(destination);
        Assert.NotNull(saved.GetEntry("word/document.xml"));
        var savedBytes = await File.ReadAllBytesAsync(destination);
        Assert.NotEqual(Convert.ToBase64String(original), Convert.ToBase64String(savedBytes));
    }

    [Fact]
    public async Task ExternalDestinationChangesAreNotOverwritten()
    {
        var markdownPath = Path.Combine(root, "conflict.md");
        await File.WriteAllTextAsync(markdownPath, "Conflict test.");
        using var result = await MarkdownToWordConverter.ConvertAsync(
            pandoc, await DocumentLoader.LoadAsync(markdownPath),
            new ReferenceDocumentPreference(Path.Combine(root, "appdata")));
        var destination = Path.Combine(root, "conflict.docx");
        await File.WriteAllBytesAsync(destination, Encoding.UTF8.GetBytes("Before confirmation"));
        var snapshot = await WordResultSaver.CaptureSnapshotAsync(destination);
        var changed = Encoding.UTF8.GetBytes("Changed after confirmation");
        await File.WriteAllBytesAsync(destination, changed);

        await Assert.ThrowsAsync<OutputChangedException>(() =>
            WordResultSaver.SaveAsync(result.OutputPath, markdownPath, destination, snapshot));
        Assert.Equal(changed, await File.ReadAllBytesAsync(destination));
    }

    private async Task<string> CreateReferenceAsync(string extension)
    {
        var sample = ReferenceFiles.GetPath("Lorem Ipsum document.docx");
        var path = Path.Combine(root, "reference-" + extension.TrimStart('.') + extension);
        var documentType = extension switch
        {
            ".docm" => "application/vnd.ms-word.document.macroEnabled.main+xml",
            ".dotm" => "application/vnd.ms-word.template.macroEnabledTemplate.main+xml",
            ".dotx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.template.main+xml",
            _ => "application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml"
        };
        var hasMacros = extension is ".docm" or ".dotm";
        using var input = ZipFile.OpenRead(sample);
        using var output = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var entry in input.Entries)
        {
            await using var entryStream = entry.Open();
            using var data = new MemoryStream();
            await entryStream.CopyToAsync(data);
            var content = data.ToArray();
            if (entry.FullName == "[Content_Types].xml")
            {
                content = EditXml(content, xml =>
                {
                    var documentOverride = xml.Root!.Elements(ContentTypesNamespace + "Override")
                        .Single(element => (string?)element.Attribute("PartName") == "/word/document.xml");
                    documentOverride.SetAttributeValue("ContentType", documentType);
                    if (hasMacros)
                        xml.Root.Add(new XElement(ContentTypesNamespace + "Default",
                            new XAttribute("Extension", "bin"),
                            new XAttribute("ContentType", "application/vnd.ms-office.vbaProject")));
                });
            }
            else if (entry.FullName == "word/document.xml")
            {
                content = EditXml(content, xml =>
                {
                    var body = xml.Root!.Element(WordNamespace + "body")!;
                    var section = body.Elements(WordNamespace + "sectPr").LastOrDefault();
                    var paragraph = new XElement(WordNamespace + "p",
                        new XElement(WordNamespace + "r",
                            new XElement(WordNamespace + "t", "REFERENCE_BODY_SENTINEL")));
                    if (section is null) body.Add(paragraph);
                    else section.AddBeforeSelf(paragraph);
                    section ??= body.Descendants(WordNamespace + "sectPr").LastOrDefault();
                    if (section is not null)
                    {
                        var margins = section.Element(WordNamespace + "pgMar");
                        if (margins is null)
                        {
                            margins = new XElement(WordNamespace + "pgMar");
                            section.Add(margins);
                        }
                        margins.SetAttributeValue(WordNamespace + "top", "1234");
                        margins.SetAttributeValue(WordNamespace + "right", "2345");
                        margins.SetAttributeValue(WordNamespace + "bottom", "3456");
                        margins.SetAttributeValue(WordNamespace + "left", "4567");
                    }
                });
            }
            else if (entry.FullName == "word/styles.xml")
            {
                content = EditXml(content, xml =>
                {
                    var normal = xml.Root!.Elements(WordNamespace + "style")
                        .FirstOrDefault(style => (string?)style.Attribute(WordNamespace + "styleId") == "Normal");
                    if (normal is null) return;
                    var properties = normal.Element(WordNamespace + "rPr");
                    if (properties is null)
                    {
                        properties = new XElement(WordNamespace + "rPr");
                        normal.Add(properties);
                    }
                    properties.Add(new XElement(WordNamespace + "color",
                        new XAttribute(WordNamespace + "val", "FF0011")));
                });
            }
            else if (hasMacros && entry.FullName == "word/_rels/document.xml.rels")
            {
                content = EditXml(content, xml => xml.Root!.Add(new XElement(RelationshipsNamespace + "Relationship",
                    new XAttribute("Id", "rIdVba"),
                    new XAttribute("Type", "http://schemas.microsoft.com/office/2006/relationships/vbaProject"),
                    new XAttribute("Target", "vbaProject.bin"))));
            }

            var copied = output.CreateEntry(entry.FullName, CompressionLevel.Optimal);
            await using var copiedStream = copied.Open();
            await copiedStream.WriteAsync(content);
        }

        if (hasMacros)
        {
            var macro = output.CreateEntry("word/vbaProject.bin", CompressionLevel.Optimal);
            await using var macroStream = macro.Open();
            await macroStream.WriteAsync(Encoding.UTF8.GetBytes("VBA_MACRO_SENTINEL"));
        }
        return path;
    }

    private static byte[] EditXml(byte[] source, Action<XDocument> edit)
    {
        using var input = new MemoryStream(source);
        var document = XDocument.Load(input);
        edit(document);
        using var output = new MemoryStream();
        document.Save(output);
        return output.ToArray();
    }

    private static async Task<string> ReadEntryAsync(ZipArchive archive, string name)
    {
        var entry = archive.GetEntry(name) ?? throw new InvalidDataException($"Missing package entry: {name}");
        await using var stream = entry.Open();
        using var reader = new StreamReader(stream);
        return await reader.ReadToEndAsync();
    }

    public void Dispose() => Directory.Delete(root, true);
}
