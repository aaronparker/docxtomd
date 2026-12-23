using System.Diagnostics;
using System.IO.Compression;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using DocxToMd.Core;
using Markdig;
using Markdig.Syntax;

namespace DocxToMd.Tests;

public sealed class ConversionTests : IDisposable
{
    private const string FirstTocEntryTitle = "Section 1: Lorem Ipsum Dolor";
    private readonly string root = Path.Combine(Path.GetTempPath(), "docxtomd-conversion-test-" + Guid.NewGuid());
    private readonly string pandoc;

    public ConversionTests()
    {
        Directory.CreateDirectory(root);
        var archivePath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..",
            "DocxToMd", "Dependencies", "Pandoc", "pandoc.zip"));
        using var archive = ZipFile.OpenRead(archivePath);
        pandoc = Path.Combine(root, "pandoc.exe");
        archive.GetEntry("pandoc-3.14/pandoc.exe")!.ExtractToFile(pandoc);
        File.SetAttributes(pandoc, FileAttributes.Normal);
    }

    [Fact]
    public async Task SavedMarkdownIncludesDocumentPropertiesWithoutYamlEndMarker()
    {
        var source = ReferenceFiles.GetPath("Lorem Ipsum document.docx");
        using var result = await PandocConverter.ConvertAsync(pandoc, source, CancellationToken.None);
        var destination = Path.Combine(root, "Lorem Ipsum document.md");
        var snapshot = await ResultSaver.CaptureSnapshotAsync(result, destination);

        await ResultSaver.SaveAsync(result, destination, snapshot);

        var saved = await File.ReadAllTextAsync(destination);
        Assert.StartsWith("---", saved);
        Assert.DoesNotContain("\n...\n", saved);
        Assert.DoesNotContain("\n...\n---", saved);
        Assert.Contains("author: Aaron Parker", saved);
    }

    [Fact]
    public async Task ConvertsSavedWordTableOfContentsToNestedLinks()
    {
        var source = ReferenceFiles.GetPath("Lorem Ipsum document.docx");
        var original = await File.ReadAllBytesAsync(source);
        using var result = await PandocConverter.ConvertAsync(pandoc, source, CancellationToken.None);
        Assert.Contains("Lorem Ipsum", Frontmatter.Parse(result.Text).Body);
        Assert.Contains($"- [{FirstTocEntryTitle}](#", result.Text);
        Assert.Contains("  - [Consectetuer adipiscing", result.Text);
        Assert.DoesNotContain("DOCXTOMDTOC", result.Text);
        Assert.Empty(result.Warnings);
        var referenceMarkdown = await File.ReadAllTextAsync(ReferenceFiles.GetPath("Lorem Ipsum document.md"));
        var expectedHeadings = Regex.Matches(referenceMarkdown, @"(?m)^#{1,6} .+$")
            .Cast<Match>().Select(match => match.Value.TrimEnd('\r')).ToArray();
        var actualHeadings = Regex.Matches(result.Text, @"(?m)^#{1,6} .+$")
            .Cast<Match>().Select(match => match.Value.TrimEnd('\r'))
            .Where(heading => heading != "# Table of Contents").ToArray();
        Assert.Equal(expectedHeadings, actualHeadings);
        var firstHeading = result.Text.IndexOf("\n# " + FirstTocEntryTitle, StringComparison.Ordinal);
        Assert.True(firstHeading >= 0);
        var toc = result.Text[..firstHeading];
        var links = Regex.Matches(toc, @"\]\(#([^)]+)\)");
        Assert.Equal(expectedHeadings.Length, links.Count);
        Assert.DoesNotMatch(@"\[\d+\]\(#", toc);
        var preview = result.Render().PreviewBody;
        foreach (Match link in links)
            Assert.Contains($"id=\"{link.Groups[1].Value}\"", preview);
        var firstList = Markdown.Parse(result.Text).Descendants<ListBlock>().First();
        Assert.NotEmpty(firstList.Descendants<ListBlock>());
        Assert.Equal(original, await File.ReadAllBytesAsync(source));
    }

    [Fact]
    public async Task MultipleTitleStyleParagraphsArePreservedAsBodyText()
    {
        var copy = CopyReferenceWithXml("multiple-title-lines.docx", (document, word) =>
        {
            var firstTitle = document.Descendants(word + "p").First(paragraph =>
                (string?)paragraph.Element(word + "pPr")?.Element(word + "pStyle")?.Attribute(word + "val")
                    == "Title");
            firstTitle.AddAfterSelf(new XElement(word + "p",
                new XElement(word + "pPr", new XElement(word + "pStyle",
                    new XAttribute(word + "val", "Title"))),
                new XElement(word + "r", new XElement(word + "t", "Second title line"))));
        });
        RemoveCoreTitle(copy);

        using var result = await PandocConverter.ConvertAsync(pandoc, copy, CancellationToken.None);

        var properties = Frontmatter.Parse(result.Text).Properties;
        Assert.Equal("Lorem Ipsum", properties.BuiltIn["title"]);
        Assert.Contains("Lorem Ipsum", result.Text);
        Assert.Contains("Second title line", result.Text);
        Assert.DoesNotContain("# Lorem Ipsum", result.Text);
        Assert.DoesNotContain("# Second title line", result.Text);
    }

    [Fact]
    public async Task ExistingWordTitlePropertyTakesPrecedenceOverTitleStyleText()
    {
        var copy = CopyReferenceWithXml("property-title-precedence.docx", (_, _) => { });
        SetCoreTitle(copy, "Metadata title");

        using var result = await PandocConverter.ConvertAsync(pandoc, copy, CancellationToken.None);

        Assert.Equal("Metadata title", Frontmatter.Parse(result.Text).Properties.BuiltIn["title"]);
        Assert.Contains("Lorem Ipsum", Frontmatter.Parse(result.Text).Body);
    }

    [Fact]
    public async Task MissingTocTargetIsRetainedAsTextWithWarning()
    {
        var copy = CopyReferenceWithXml("missing-target.docx", (document, word) =>
        {
            var link = FindTocLink(document, word, FirstTocEntryTitle);
            link.SetAttributeValue(word + "anchor", "_TocMissing");
        });

        using var result = await PandocConverter.ConvertAsync(pandoc, copy, CancellationToken.None);
        Assert.Contains($"- {FirstTocEntryTitle}", result.Text);
        Assert.DoesNotContain($"- [{FirstTocEntryTitle}]", result.Text);
        Assert.Contains(FirstTocEntryTitle, result.Warnings);
        Assert.Contains("- [Section 2: Lorem Ipsum Dolor](#", result.Text);
    }

    [Fact]
    public async Task TocWithoutHyperlinksUsesPageReferenceBookmark()
    {
        var copy = CopyReferenceWithXml("toc-without-hyperlink.docx", (document, word) =>
        {
            var link = FindTocLink(document, word, FirstTocEntryTitle);
            link.ReplaceWith(link.Nodes().ToArray());
        });

        using var result = await PandocConverter.ConvertAsync(pandoc, copy, CancellationToken.None);
        Assert.Contains($"- [{FirstTocEntryTitle}](#", result.Text);
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public async Task ConvertsSimpleTocAndSimplePageReferenceFields()
    {
        var copy = CopyReferenceWithXml("simple-toc.docx", (document, word) =>
        {
            var link = FindTocLink(document, word, FirstTocEntryTitle);
            var anchor = (string)link.Attribute(word + "anchor")!;
            var heading = FindTocHeading(document, word, anchor);
            var oldToc = document.Descendants(word + "instrText")
                .First(element => element.Value.TrimStart().StartsWith("TOC ", StringComparison.Ordinal));
            oldToc.Ancestors(word + "sdt").First().Remove();
            heading.AddBeforeSelf(new XElement(word + "p",
                new XElement(word + "pPr", new XElement(word + "pStyle", new XAttribute(word + "val", "TOC1"))),
                new XElement(word + "fldSimple", new XAttribute(word + "instr", @" TOC \h "),
                    new XElement(word + "r", new XElement(word + "t", FirstTocEntryTitle)),
                    new XElement(word + "r", new XElement(word + "tab")),
                    new XElement(word + "fldSimple", new XAttribute(word + "instr", $@" PAGEREF {anchor} \h "),
                        new XElement(word + "r", new XElement(word + "t", "1"))))));
        });

        using var result = await PandocConverter.ConvertAsync(pandoc, copy, CancellationToken.None);
        Assert.Contains($"- [{FirstTocEntryTitle}](#", result.Text);
        Assert.DoesNotContain($"{FirstTocEntryTitle} 1", result.Text);
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public async Task ParagraphWithTocStyleOutsideFieldIsNotConverted()
    {
        var copy = CopyReferenceWithXml("manual-toc.docx", (document, word) =>
        {
            var link = FindTocLink(document, word, FirstTocEntryTitle);
            var anchor = (string)link.Attribute(word + "anchor")!;
            var heading = FindTocHeading(document, word, anchor);
            heading.AddBeforeSelf(new XElement(word + "p",
                new XElement(word + "pPr", new XElement(word + "pStyle", new XAttribute(word + "val", "TOC1"))),
                new XElement(word + "r", new XElement(word + "t", "Manual Contents"))));
        });

        using var result = await PandocConverter.ConvertAsync(pandoc, copy, CancellationToken.None);
        Assert.Contains("Manual Contents", result.Text.Split('\n', StringSplitOptions.TrimEntries));
        Assert.DoesNotContain("- Manual Contents", result.Text);
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public async Task UnsupportedTocStructureIsPreservedWithWarning()
    {
        var copy = CopyReferenceWithXml("unsupported-toc.docx", (document, word) =>
        {
            var instruction = document.Descendants(word + "instrText")
                .First(element => element.Value.TrimStart().StartsWith("TOC ", StringComparison.Ordinal));
            instruction.Ancestors(word + "p").First().Element(word + "pPr")!
                .Element(word + "pStyle")!.SetAttributeValue(word + "val", "Normal");
        });

        using var result = await PandocConverter.ConvertAsync(pandoc, copy, CancellationToken.None);
        Assert.Contains(FirstTocEntryTitle, result.Text);
        Assert.DoesNotContain("DOCXTOMDTOC", result.Text);
        Assert.Contains("field structure is unsupported", result.Warnings);
    }

    private static XElement FindTocLink(XDocument document, XNamespace word, string title) =>
        document.Descendants(word + "hyperlink").First(link =>
            ((string?)link.Attribute(word + "anchor"))?.StartsWith("_Toc", StringComparison.Ordinal) == true &&
            string.Concat(link.Descendants(word + "t").Select(text => text.Value))
                .TrimStart().StartsWith(title, StringComparison.Ordinal));

    private static XElement FindTocHeading(XDocument document, XNamespace word, string anchor) =>
        document.Descendants(word + "p")
            .First(paragraph => paragraph.Descendants(word + "bookmarkStart")
                .Any(bookmark => (string?)bookmark.Attribute(word + "name") == anchor));

    private string CopyReferenceWithXml(string name, Action<XDocument, XNamespace> edit)
    {
        var source = ReferenceFiles.GetPath("Lorem Ipsum document.docx");
        var copy = Path.Combine(root, name);
        File.Copy(source, copy);
        using var archive = ZipFile.Open(copy, ZipArchiveMode.Update);
        var file = archive.GetEntry("word/document.xml")!;
        XDocument document;
        using (var stream = file.Open()) document = XDocument.Load(stream);
        edit(document, "http://schemas.openxmlformats.org/wordprocessingml/2006/main");
        file.Delete();
        using var output = archive.CreateEntry("word/document.xml").Open();
        document.Save(output);
        return copy;
    }

    private static void RemoveCoreTitle(string path) => SetCoreTitle(path, null);

    private static void SetCoreTitle(string path, string? title)
    {
        XNamespace dc = "http://purl.org/dc/elements/1.1/";
        using var archive = ZipFile.Open(path, ZipArchiveMode.Update);
        var entry = archive.GetEntry("docProps/core.xml");
        if (entry is null) return;
        XDocument properties;
        using (var stream = entry.Open()) properties = XDocument.Load(stream);
        var titleElement = properties.Root?.Element(dc + "title");
        if (title is null) titleElement?.Remove();
        else if (titleElement is null) properties.Root!.Add(new XElement(dc + "title", title));
        else titleElement.Value = title;
        var name = entry.FullName;
        entry.Delete();
        using var output = archive.CreateEntry(name).Open();
        properties.Save(output);
    }

    [Fact]
    public async Task ConvertsAndSavesImagesOutsideTemporaryStorage()
    {
        var source = await CreateSourceAsync();
        var original = await File.ReadAllBytesAsync(source);
        using var result = await PandocConverter.ConvertAsync(pandoc, source, CancellationToken.None);
        Assert.True(result.IsUnsaved);
        Assert.Contains("# Heading", result.Text);
        Assert.Single(result.Assets);
        Assert.Single(result.Render().Images);
        var originalText = result.Text;
        await File.WriteAllBytesAsync(Path.Combine(result.DirectoryPath, "outside.png"), [1, 2, 3]);
        result.Text += "\n![outside](outside.png)\n![remote](https://example.com/image.png)\n";
        var restrictedPreview = result.Render();
        Assert.Single(restrictedPreview.Images);
        Assert.Contains("data:,", restrictedPreview.PreviewBody);
        result.Text = originalText;

        var output = Path.Combine(root, "Report.md");
        var firstSnapshot = await ResultSaver.CaptureSnapshotAsync(result, output);
        await ResultSaver.SaveAsync(result, output, firstSnapshot);
        var saved = await File.ReadAllTextAsync(output);
        Assert.Contains("Report.assets/", saved);
        Assert.DoesNotContain("](assets/", saved);
        Assert.False(result.IsUnsaved);
        Assert.Equal(output, result.Destination);
        Assert.Equal(original, await File.ReadAllBytesAsync(source));
        Assert.Single((await DocumentLoader.LoadAsync(output)).Images);

        var secondOutput = Path.Combine(root, "Report 2.md");
        var existingDirectory = Path.Combine(root, "Report 2.assets");
        Directory.CreateDirectory(existingDirectory);
        var unrelated = Path.Combine(existingDirectory, "keep.txt");
        await File.WriteAllTextAsync(unrelated, "keep");
        var asset = Assert.Single(result.Assets);
        result.Text = $"![{asset}]({asset})\n\n![reference][image]\n\n[image]: {asset}\n";
        result.IsUnsaved = true;
        var secondSnapshot = await ResultSaver.CaptureSnapshotAsync(result, secondOutput);
        await ResultSaver.SaveAsync(result, secondOutput, secondSnapshot);
        var secondSaved = await File.ReadAllTextAsync(secondOutput);
        Assert.Contains("Report%202.assets/", secondSaved);
        Assert.Equal("keep", await File.ReadAllTextAsync(unrelated));
        Assert.False(result.IsUnsaved);
        Assert.Single((await DocumentLoader.LoadAsync(secondOutput)).Images);

        result.Dispose();
        Assert.Single((await DocumentLoader.LoadAsync(output)).Images);
    }

    [Fact]
    public async Task FloatingImageAppearsAtItsAnchorAndKeepsItsAsset()
    {
        var source = await CreateSourceAsync();
        EditDocumentXml(source, (document, word) =>
        {
            XNamespace wp = "http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing";
            var drawing = document.Descendants(wp + "inline").Single();
            drawing.Name = wp + "anchor";
            drawing.SetAttributeValue("simplePos", "0");
            drawing.SetAttributeValue("relativeHeight", "0");
            drawing.SetAttributeValue("behindDoc", "0");
            drawing.SetAttributeValue("locked", "0");
            drawing.SetAttributeValue("layoutInCell", "1");
            drawing.SetAttributeValue("allowOverlap", "1");
            drawing.AddFirst(
                new XElement(wp + "simplePos", new XAttribute("x", "0"), new XAttribute("y", "0")),
                new XElement(wp + "positionH", new XAttribute("relativeFrom", "column"), new XElement(wp + "posOffset", "0")),
                new XElement(wp + "positionV", new XAttribute("relativeFrom", "paragraph"), new XElement(wp + "posOffset", "0")));
            drawing.Element(wp + "extent")!.AddAfterSelf(new XElement(wp + "wrapNone"));
            var run = drawing.Ancestors(word + "r").First();
            run.AddBeforeSelf(TextRun(word, "Before "));
            run.AddAfterSelf(TextRun(word, " After"));
        });

        var original = await File.ReadAllBytesAsync(source);
        using var result = await PandocConverter.ConvertAsync(pandoc, source, CancellationToken.None);
        Assert.Matches(@"Before\s*!\[Picture\]\(assets/[^)]+\)\s*After", result.Text);
        Assert.Single(result.Assets);
        Assert.Single(result.Render().Images);
        Assert.Equal(original, await File.ReadAllBytesAsync(source));
    }

    [Fact]
    public async Task LegacyFloatingImageAppearsAtItsAnchor()
    {
        var source = await CreateSourceAsync();
        EditDocumentXml(source, (document, word) =>
        {
            XNamespace a = "http://schemas.openxmlformats.org/drawingml/2006/main";
            XNamespace rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
            XNamespace v = "urn:schemas-microsoft-com:vml";
            var drawing = document.Descendants(word + "drawing").Single();
            var id = (string)drawing.Descendants(a + "blip").Single().Attribute(rel + "embed")!;
            var run = drawing.Parent!;
            run.AddBeforeSelf(TextRun(word, "Before "));
            run.AddAfterSelf(TextRun(word, " After"));
            drawing.ReplaceWith(new XElement(word + "pict",
                new XElement(v + "shape", new XAttribute("id", "image1"),
                    new XAttribute("style", "position:absolute;width:72pt;height:72pt"),
                    new XElement(v + "imagedata", new XAttribute(rel + "id", id),
                        new XAttribute("title", "Picture")))));
        });

        using var result = await PandocConverter.ConvertAsync(pandoc, source, CancellationToken.None);
        Assert.Contains("Before", result.Text);
        Assert.Contains("After", result.Text);
        Assert.Single(result.Assets);
        Assert.Single(result.Render().Images);
    }

    [Fact]
    public async Task LegacyFloatingGroupKeepsPicturesAndText()
    {
        var source = await CreateSourceAsync();
        EditDocumentXml(source, (document, word) =>
        {
            XNamespace a = "http://schemas.openxmlformats.org/drawingml/2006/main";
            XNamespace rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
            XNamespace v = "urn:schemas-microsoft-com:vml";
            var drawing = document.Descendants(word + "drawing").Single();
            var id = (string)drawing.Descendants(a + "blip").Single().Attribute(rel + "embed")!;
            var picture = new XElement(v + "shape", new XAttribute("id", "image1"),
                new XAttribute("style", "width:72pt;height:72pt"),
                new XElement(v + "imagedata", new XAttribute(rel + "id", id)));
            var box = new XElement(v + "shape", new XAttribute("id", "box1"),
                new XElement(v + "textbox", new XElement(word + "txbxContent",
                    new XElement(word + "p", TextRun(word, "Legacy group text")))));
            var shape = new XElement(v + "oval", new XAttribute("alt", "Legacy oval"));
            drawing.ReplaceWith(new XElement(word + "pict",
                new XElement(v + "group", new XAttribute("style", "position:absolute"), picture, box, shape)));
        });

        using var result = await PandocConverter.ConvertAsync(pandoc, source, CancellationToken.None);
        Assert.Single(result.Assets);
        Assert.Single(result.Render().Images);
        Assert.Contains("Legacy group text", result.Text);
        Assert.Contains("Legacy oval", result.Text);
        Assert.Contains("Legacy oval", result.Warnings);
    }

    [Fact]
    public async Task FloatingEmbeddedObjectKeepsItsPreview()
    {
        var source = await CreateSourceAsync();
        EditDocumentXml(source, (document, word) =>
        {
            XNamespace a = "http://schemas.openxmlformats.org/drawingml/2006/main";
            XNamespace rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
            XNamespace v = "urn:schemas-microsoft-com:vml";
            XNamespace office = "urn:schemas-microsoft-com:office:office";
            var drawing = document.Descendants(word + "drawing").Single();
            var id = (string)drawing.Descendants(a + "blip").Single().Attribute(rel + "embed")!;
            drawing.ReplaceWith(new XElement(word + "object",
                new XElement(v + "shape", new XAttribute("id", "object1"),
                    new XAttribute("alt", "Embedded chart"),
                    new XAttribute("style", "position:absolute;width:72pt;height:72pt"),
                    new XElement(v + "imagedata", new XAttribute(rel + "id", id))),
                new XElement(office + "OLEObject", new XAttribute("Type", "Embed"))));
        });

        using var result = await PandocConverter.ConvertAsync(pandoc, source, CancellationToken.None);
        Assert.Single(result.Assets);
        Assert.Single(result.Render().Images);
    }

    [Fact]
    public async Task FloatingTextBoxAppearsAtItsAnchor()
    {
        var source = await CreateSourceWithoutImagesAsync();
        EditDocumentXml(source, (document, word) =>
        {
            XNamespace v = "urn:schemas-microsoft-com:vml";
            var body = document.Descendants(word + "body").Single();
            body.Elements(word + "p").First().AddAfterSelf(new XElement(word + "p",
                TextRun(word, "Before "),
                new XElement(word + "r", new XElement(word + "pict",
                    new XElement(v + "shape", new XAttribute("id", "box1"),
                        new XAttribute("style", "position:absolute;width:100pt;height:50pt"),
                        new XElement(v + "textbox", new XElement(word + "txbxContent",
                            new XElement(word + "p", TextRun(word, "Box content"))))))),
                TextRun(word, " After")));
        });

        using var result = await PandocConverter.ConvertAsync(pandoc, source, CancellationToken.None);
        Assert.Matches(@"Before\s+Box content\s+After", result.Text);
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public async Task ModernFloatingTextBoxAppearsAtItsAnchor()
    {
        var source = await CreateSourceWithoutImagesAsync();
        EditDocumentXml(source, (document, word) =>
        {
            XNamespace a = "http://schemas.openxmlformats.org/drawingml/2006/main";
            XNamespace wps = "http://schemas.microsoft.com/office/word/2010/wordprocessingShape";
            var shape = new XElement(wps + "wsp",
                new XElement(wps + "cNvSpPr", new XAttribute("txBox", "1")),
                new XElement(wps + "spPr"),
                new XElement(wps + "txbx", new XElement(word + "txbxContent",
                    new XElement(word + "p", TextRun(word, "Modern box content")))),
                new XElement(wps + "bodyPr"));
            var drawing = FloatingDrawing(word, "Modern text box",
                new XElement(a + "graphic", new XElement(a + "graphicData",
                    new XAttribute("uri", wps.NamespaceName), shape)));
            var body = document.Descendants(word + "body").Single();
            body.Elements(word + "p").First().AddAfterSelf(new XElement(word + "p",
                TextRun(word, "Before "), new XElement(word + "r", drawing), TextRun(word, " After")));
        });

        using var result = await PandocConverter.ConvertAsync(pandoc, source, CancellationToken.None);
        Assert.Matches(@"Before\s+Modern box content\s+After", result.Text);
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public async Task ModernFloatingTextBoxKeepsFormattingAndImages()
    {
        var source = await CreateSourceAsync();
        EditDocumentXml(source, (document, word) =>
        {
            XNamespace a = "http://schemas.openxmlformats.org/drawingml/2006/main";
            XNamespace wps = "http://schemas.microsoft.com/office/word/2010/wordprocessingShape";
            var oldDrawing = document.Descendants(word + "drawing").Single();
            var imageRun = new XElement(oldDrawing.Parent!);
            oldDrawing.Parent!.Remove();
            var bold = TextRun(word, "Bold text");
            bold.AddFirst(new XElement(word + "rPr", new XElement(word + "b")));
            var shape = new XElement(wps + "wsp",
                new XElement(wps + "spPr"), new XElement(wps + "txbx",
                    new XElement(word + "txbxContent", new XElement(word + "p", bold),
                        new XElement(word + "p", TextRun(word, "Second paragraph "), imageRun))),
                new XElement(wps + "bodyPr"));
            var drawing = FloatingDrawing(word, "Text box",
                new XElement(a + "graphic", new XElement(a + "graphicData",
                    new XAttribute("uri", wps.NamespaceName), shape)));
            document.Descendants(word + "body").Single().Elements(word + "p").First()
                .AddAfterSelf(new XElement(word + "p", TextRun(word, "Before "),
                    new XElement(word + "r", drawing), TextRun(word, " After")));
        });

        using var result = await PandocConverter.ConvertAsync(pandoc, source, CancellationToken.None);
        Assert.Contains("**Bold text**", result.Text);
        Assert.Contains("Second paragraph", result.Text);
        Assert.Single(result.Assets);
        Assert.Single(result.Render().Images);
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public async Task FloatingTextBoxInFootnoteIsIncluded()
    {
        var markdown = Path.Combine(root, "footnote.md");
        var source = Path.Combine(root, "footnote.docx");
        await File.WriteAllTextAsync(markdown, "Reference[^1]\n\n[^1]: Footnote before.\n");
        var start = new ProcessStartInfo(pandoc) { WorkingDirectory = root, UseShellExecute = false, CreateNoWindow = true };
        foreach (var argument in new[] { markdown, "-o", source }) start.ArgumentList.Add(argument);
        using (var process = Process.Start(start)!)
        {
            await process.WaitForExitAsync();
            Assert.Equal(0, process.ExitCode);
        }
        EditPackageXml(source, "word/footnotes.xml", (document, word) =>
        {
            XNamespace a = "http://schemas.openxmlformats.org/drawingml/2006/main";
            XNamespace wps = "http://schemas.microsoft.com/office/word/2010/wordprocessingShape";
            var shape = new XElement(wps + "wsp",
                new XElement(wps + "spPr"), new XElement(wps + "txbx",
                    new XElement(word + "txbxContent", new XElement(word + "p", TextRun(word, "Footnote box")))),
                new XElement(wps + "bodyPr"));
            var drawing = FloatingDrawing(word, "Text box",
                new XElement(a + "graphic", new XElement(a + "graphicData",
                    new XAttribute("uri", wps.NamespaceName), shape)));
            document.Descendants(word + "p")
                .First(paragraph => paragraph.Value.Contains("Footnote before", StringComparison.Ordinal))
                .Add(new XElement(word + "r", drawing));
        });

        using var result = await PandocConverter.ConvertAsync(pandoc, source, CancellationToken.None);
        Assert.Contains("Footnote before", result.Text);
        Assert.Contains("Footnote box", result.Text);
        Assert.Empty(result.Warnings);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ModernFloatingShapeIncludesDescriptionAndWarning(bool descriptionOnShape)
    {
        var source = await CreateSourceWithoutImagesAsync();
        EditDocumentXml(source, (document, word) =>
        {
            XNamespace a = "http://schemas.openxmlformats.org/drawingml/2006/main";
            XNamespace wps = "http://schemas.microsoft.com/office/word/2010/wordprocessingShape";
            var drawing = FloatingDrawing(word, descriptionOnShape ? "" : "Blue arrow",
                new XElement(a + "graphic", new XElement(a + "graphicData",
                    new XAttribute("uri", wps.NamespaceName),
                    new XElement(wps + "wsp",
                        new XElement(wps + "cNvPr", new XAttribute("descr", descriptionOnShape ? "Blue arrow" : "")),
                        new XElement(wps + "spPr"),
                        new XElement(a + "txBody", new XElement(a + "p",
                            new XElement(a + "r", new XElement(a + "t", "Visible shape text"))))))));
            document.Descendants(word + "body").Single().Elements(word + "p").First()
                .AddAfterSelf(new XElement(word + "p", TextRun(word, "Before "),
                    new XElement(word + "r", drawing), TextRun(word, " After")));
        });

        using var result = await PandocConverter.ConvertAsync(pandoc, source, CancellationToken.None);
        Assert.Contains("Blue arrow", result.Text);
        Assert.Contains("Visible shape text", result.Text);
        Assert.Contains("Blue arrow", result.Warnings);
    }

    [Fact]
    public async Task FloatingGroupPreservesPicturesAndTextAndWarnsForOtherShapes()
    {
        var source = await CreateSourceAsync();
        EditDocumentXml(source, (document, word) =>
        {
            XNamespace a = "http://schemas.openxmlformats.org/drawingml/2006/main";
            XNamespace picture = "http://schemas.openxmlformats.org/drawingml/2006/picture";
            XNamespace wpg = "http://schemas.microsoft.com/office/word/2010/wordprocessingGroup";
            XNamespace wps = "http://schemas.microsoft.com/office/word/2010/wordprocessingShape";
            var oldDrawing = document.Descendants(word + "drawing").Single();
            var oldPicture = new XElement(oldDrawing.Descendants(picture + "pic").Single());
            var group = new XElement(wpg + "wgp", oldPicture,
                new XElement(wps + "wsp",
                    new XElement(wps + "txbx", new XElement(word + "txbxContent",
                        new XElement(word + "p", TextRun(word, "Grouped box"))))),
                new XElement(wps + "wsp", new XElement(wps + "cNvPr", new XAttribute("descr", "Grouped arrow")),
                    new XElement(a + "txBody", new XElement(a + "p",
                        new XElement(a + "r", new XElement(a + "t", "Grouped shape text"))))),
                new XElement(wpg + "graphicFrame",
                    new XElement(wpg + "cNvPr", new XAttribute("descr", "Grouped chart")),
                    new XElement(a + "t", "Chart text")),
                new XElement(wpg + "contentPart",
                    new XElement(wpg + "cNvPr", new XAttribute("descr", "Grouped content"))));
            oldDrawing.ReplaceWith(FloatingDrawing(word, "Group",
                new XElement(a + "graphic", new XElement(a + "graphicData",
                    new XAttribute("uri", wpg.NamespaceName), group))));
        });

        using var result = await PandocConverter.ConvertAsync(pandoc, source, CancellationToken.None);
        Assert.Single(result.Assets);
        Assert.Single(result.Render().Images);
        Assert.Contains("Grouped box", result.Text);
        Assert.Contains("Grouped arrow", result.Text);
        Assert.Contains("Grouped shape text", result.Text);
        Assert.Contains("Grouped arrow", result.Warnings);
        Assert.Contains("Grouped chart", result.Text);
        Assert.Contains("Chart text", result.Text);
        Assert.Contains("Grouped chart", result.Warnings);
        Assert.Contains("Grouped content", result.Text);
        Assert.Contains("Grouped content", result.Warnings);
    }

    [Fact]
    public async Task AlternateFloatingTextBoxAppearsOnlyOnce()
    {
        var source = await CreateSourceWithoutImagesAsync();
        EditDocumentXml(source, (document, word) =>
        {
            XNamespace a = "http://schemas.openxmlformats.org/drawingml/2006/main";
            XNamespace mc = "http://schemas.openxmlformats.org/markup-compatibility/2006";
            XNamespace v = "urn:schemas-microsoft-com:vml";
            XNamespace wps = "http://schemas.microsoft.com/office/word/2010/wordprocessingShape";
            var content = new XElement(word + "txbxContent", new XElement(word + "p", TextRun(word, "Alternate box")));
            var drawing = FloatingDrawing(word, "Text box",
                new XElement(a + "graphic", new XElement(a + "graphicData",
                    new XAttribute("uri", wps.NamespaceName),
                    new XElement(wps + "wsp", new XElement(wps + "spPr"),
                        new XElement(wps + "txbx", new XElement(content)), new XElement(wps + "bodyPr")))));
            var alternate = new XElement(mc + "AlternateContent",
                new XElement(mc + "Choice", new XAttribute("Requires", "wps"), drawing),
                new XElement(mc + "Fallback", new XElement(word + "pict",
                    new XElement(v + "shape", new XAttribute("style", "position:absolute"),
                        new XElement(v + "textbox", content)))));
            document.Descendants(word + "body").Single().Elements(word + "p").First()
                .AddAfterSelf(new XElement(word + "p", TextRun(word, "Before "),
                    new XElement(word + "r", alternate), TextRun(word, " After")));
        });

        using var result = await PandocConverter.ConvertAsync(pandoc, source, CancellationToken.None);
        Assert.Single(Regex.Matches(result.Text, "Alternate box"));
        Assert.Matches(@"Before\s+Alternate box\s+After", result.Text);
    }

    [Theory]
    [InlineData("Red circle")]
    [InlineData(null)]
    public async Task UnrenderableFloatingShapeIncludesDescriptionAndWarning(string? description)
    {
        var source = await CreateSourceWithoutImagesAsync();
        EditDocumentXml(source, (document, word) =>
        {
            XNamespace v = "urn:schemas-microsoft-com:vml";
            var body = document.Descendants(word + "body").Single();
            var shape = new XElement(v + "shape", new XAttribute("id", "shape1"),
                new XAttribute("style", "position:absolute"));
            if (description is not null) shape.SetAttributeValue("alt", description);
            body.Elements(word + "p").First().AddAfterSelf(new XElement(word + "p",
                TextRun(word, "Before "),
                new XElement(word + "r", new XElement(word + "pict", shape)),
                TextRun(word, " After")));
        });

        using var result = await PandocConverter.ConvertAsync(pandoc, source, CancellationToken.None);
        Assert.Contains(description ?? "Floating object", result.Text);
        Assert.Contains(description ?? "no description", result.Warnings);
    }

    private static XElement TextRun(XNamespace word, string text) =>
        new(word + "r", new XElement(word + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), text));

    private static XElement FloatingDrawing(XNamespace word, string description, XElement graphic)
    {
        XNamespace wp = "http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing";
        return new XElement(word + "drawing", new XElement(wp + "anchor",
            new XAttribute("simplePos", "0"), new XAttribute("relativeHeight", "0"),
            new XAttribute("behindDoc", "0"), new XAttribute("locked", "0"),
            new XAttribute("layoutInCell", "1"), new XAttribute("allowOverlap", "1"),
            new XElement(wp + "simplePos", new XAttribute("x", "0"), new XAttribute("y", "0")),
            new XElement(wp + "positionH", new XAttribute("relativeFrom", "column"), new XElement(wp + "posOffset", "0")),
            new XElement(wp + "positionV", new XAttribute("relativeFrom", "paragraph"), new XElement(wp + "posOffset", "0")),
            new XElement(wp + "extent", new XAttribute("cx", "914400"), new XAttribute("cy", "457200")),
            new XElement(wp + "wrapNone"),
            new XElement(wp + "docPr", new XAttribute("id", "42"), new XAttribute("name", "Shape 42"),
                new XAttribute("descr", description)),
            new XElement(wp + "cNvGraphicFramePr"), graphic));
    }

    private static void EditDocumentXml(string source, Action<XDocument, XNamespace> edit) =>
        EditPackageXml(source, "word/document.xml", edit);

    private static void EditPackageXml(string source, string path, Action<XDocument, XNamespace> edit)
    {
        using var archive = ZipFile.Open(source, ZipArchiveMode.Update);
        var entry = archive.GetEntry(path)!;
        XDocument document;
        using (var stream = entry.Open()) document = XDocument.Load(stream);
        edit(document, document.Root!.Name.Namespace);
        entry.Delete();
        using var output = archive.CreateEntry(path).Open();
        document.Save(output);
    }

    [Fact]
    public async Task FailedAndCancelledConversionLeavePreviousResultUntouched()
    {
        var source = await CreateSourceAsync();
        using var previous = await PandocConverter.ConvertAsync(pandoc, source, CancellationToken.None);
        previous.Text += "\nEdit";
        var text = previous.Text;
        var invalid = Path.Combine(root, "invalid.docx");
        await File.WriteAllTextAsync(invalid, "not a docx");
        await Assert.ThrowsAsync<InvalidOperationException>(() => PandocConverter.ConvertAsync(pandoc, invalid, CancellationToken.None));
        using var cancelled = new CancellationTokenSource(TimeSpan.FromMilliseconds(10));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => PandocConverter.ConvertAsync(pandoc, source, cancelled.Token));
        Assert.Equal(text, previous.Text);
        Assert.True(previous.IsUnsaved);
        Assert.Single(previous.Render().Images);
    }

    [Fact]
    public async Task SaveFailureDoesNotClearUnsavedState()
    {
        var source = await CreateSourceAsync();
        using var result = await PandocConverter.ConvertAsync(pandoc, source, CancellationToken.None);
        var destination = Path.Combine(root, "directory.md");
        Directory.CreateDirectory(destination);
        var snapshot = await ResultSaver.CaptureSnapshotAsync(result, destination);
        await Assert.ThrowsAnyAsync<Exception>(() => ResultSaver.SaveAsync(result, destination, snapshot));
        Assert.True(result.IsUnsaved);
        Assert.Null(result.Destination);

        var outside = Path.Combine(root, "outside");
        Directory.CreateDirectory(outside);
        Directory.CreateSymbolicLink(Path.Combine(root, "blocked.assets"), outside);
        var blockedOutput = Path.Combine(root, "blocked.md");
        await Assert.ThrowsAsync<IOException>(async () =>
        {
            var blockedSnapshot = await ResultSaver.CaptureSnapshotAsync(result, blockedOutput);
            await ResultSaver.SaveAsync(result, blockedOutput, blockedSnapshot);
        });
        Assert.Empty(Directory.GetFileSystemEntries(outside));
        Assert.True(result.IsUnsaved);
        Assert.Null(result.Destination);
    }

    [Fact]
    public async Task ExternalOutputChangeRequiresAChangedSnapshotBeforeOverwrite()
    {
        var source = await CreateSourceAsync();
        using var result = await PandocConverter.ConvertAsync(pandoc, source, CancellationToken.None);
        var destination = Path.Combine(root, "Report.md");
        var approval = await ResultSaver.CaptureSnapshotAsync(result, destination);
        await ResultSaver.SaveAsync(result, destination, approval);

        result.Text += "\nUser edit";
        result.IsUnsaved = true;
        var savedVersion = result.SavedSnapshot!;
        await File.WriteAllTextAsync(destination, "external change");
        var assetName = Assert.Single(result.Assets);
        var assetTarget = Path.Combine(root, "Report.assets",
            assetName["assets/".Length..].Replace('/', Path.DirectorySeparatorChar));
        var externalAsset = new byte[] { 4, 5, 6 };
        await File.WriteAllBytesAsync(assetTarget, externalAsset);
        var externalVersion = await ResultSaver.CaptureSnapshotAsync(result, destination);

        Assert.False(savedVersion.Matches(externalVersion));
        Assert.Contains(destination, externalVersion.ChangedPathsFrom(savedVersion));
        Assert.Contains(assetTarget, externalVersion.ChangedPathsFrom(savedVersion));
        await Assert.ThrowsAsync<OutputChangedException>(() =>
            ResultSaver.SaveAsync(result, destination, savedVersion));
        Assert.Equal("external change", await File.ReadAllTextAsync(destination));
        Assert.Equal(externalAsset, await File.ReadAllBytesAsync(assetTarget));
        Assert.True(result.IsUnsaved);
    }

    [Fact]
    public async Task FailureAfterReplacingAnAssetRestoresItAndRemovesNewOutput()
    {
        var source = await CreateSourceAsync();
        using var result = await PandocConverter.ConvertAsync(pandoc, source, CancellationToken.None);
        var destination = Path.Combine(root, "occupied.md");
        Directory.CreateDirectory(destination);
        var assetName = Assert.Single(result.Assets);
        var assetTarget = Path.Combine(root, "occupied.assets",
            assetName["assets/".Length..].Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(assetTarget)!);
        var originalAsset = new byte[] { 9, 8, 7 };
        await File.WriteAllBytesAsync(assetTarget, originalAsset);

        var snapshot = await ResultSaver.CaptureSnapshotAsync(result, destination);
        await Assert.ThrowsAnyAsync<Exception>(() => ResultSaver.SaveAsync(result, destination, snapshot));

        Assert.Equal(originalAsset, await File.ReadAllBytesAsync(assetTarget));
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(assetTarget)!));
        Assert.True(result.IsUnsaved);
        Assert.Null(result.Destination);
    }

    [Fact]
    public async Task SavingWithoutImagesDoesNotCreateAnAssetsFolder()
    {
        var source = await CreateSourceWithoutImagesAsync();
        using var result = await PandocConverter.ConvertAsync(pandoc, source, CancellationToken.None);
        var destination = Path.Combine(root, "No images.md");
        var snapshot = await ResultSaver.CaptureSnapshotAsync(result, destination);

        await ResultSaver.SaveAsync(result, destination, snapshot);

        Assert.Empty(result.Assets);
        Assert.False(Directory.Exists(Path.Combine(root, "No images.assets")));
        Assert.True(File.Exists(destination));
        Assert.False(result.IsUnsaved);
    }

    [Fact]
    public async Task BatchKeepsEachSavedResultAndContinuesAfterAFailure()
    {
        var first = await CreateSourceAsync();
        var second = await CreateSourceWithoutImagesAsync();
        var invalid = Path.Combine(root, "invalid.docx");
        await File.WriteAllTextAsync(invalid, "Not a Word document");
        var original = await File.ReadAllBytesAsync(first);
        var batch = new ConversionBatch();
        batch.AddFiles([first, invalid, second], root);
        await batch.RunAsync(SaveBatchItemAsync, CancellationToken.None);

        Assert.Equal(new[] { ConversionItemStatus.Succeeded, ConversionItemStatus.Failed, ConversionItemStatus.Succeeded },
            batch.Items.Select(item => item.Status));
        Assert.Contains("not a valid DOCX", batch.Items[1].Details);
        Assert.Contains("Heading", batch.Items[0].Preview!.PreviewBody);
        Assert.Single(batch.Items[0].Preview!.Images);
        Assert.Contains("Text only", batch.Items[2].Preview!.PreviewBody);
        Assert.Empty(batch.Items[2].Preview!.Images);
        Assert.Equal(original, await File.ReadAllBytesAsync(first));
        var saved = batch.Items[0].Result!.Destination!;
        var temporary = batch.Items[0].Result!.DirectoryPath;
        Assert.True(File.Exists(saved));

        await batch.RunAsync((_, _) => throw new InvalidOperationException("Nothing should run without Retry."),
            CancellationToken.None);
        Assert.Equal(ConversionItemStatus.Succeeded, batch.Items[0].Status);
        batch.Clear();
        Assert.False(Directory.Exists(temporary));
        Assert.True(File.Exists(saved));
        Assert.True(File.Exists(first));
    }

    [Fact]
    public async Task BatchStopRetainsCompletedOutputsAndResumeDoesNotReconvertThem()
    {
        var first = await CreateSourceAsync();
        var second = await CreateSourceWithoutImagesAsync();
        var batch = new ConversionBatch();
        batch.AddFiles([first, second], root);
        using var cancellation = new CancellationTokenSource();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var run = batch.RunAsync(async (item, token) =>
        {
            if (item.SourcePath == second)
            {
                entered.SetResult();
                await Task.Delay(Timeout.Infinite, token);
            }
            return await SaveBatchItemAsync(item, token);
        }, cancellation.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(30));
        cancellation.Cancel();
        await run;
        var completed = batch.Items[0].Result;
        var preview = batch.Items[0].Preview;
        Assert.Equal(ConversionItemStatus.Succeeded, batch.Items[0].Status);
        Assert.Equal(ConversionItemStatus.Pending, batch.Items[1].Status);
        Assert.True(File.Exists(completed!.Destination));

        var resumed = new List<string>();
        await batch.RunAsync((item, token) =>
        {
            resumed.Add(item.SourcePath);
            return SaveBatchItemAsync(item, token);
        }, CancellationToken.None);
        Assert.Equal(new[] { second }, resumed);
        Assert.Same(completed, batch.Items[0].Result);
        Assert.Same(preview, batch.Items[0].Preview);
        Assert.All(batch.Items, item => Assert.Equal(ConversionItemStatus.Succeeded, item.Status));
        batch.Clear();
    }

    [Fact]
    public async Task BatchDetectsSameNameMarkdownAndAssetConflictsWithoutReplacingEarlierOutput()
    {
        var first = await CreateSourceAsync();
        var otherFolder = Path.Combine(root, "other");
        Directory.CreateDirectory(otherFolder);
        var second = Path.Combine(otherFolder, Path.GetFileName(first));
        File.Copy(first, second);
        var batch = new ConversionBatch();
        batch.AddFiles([first, second], root);
        await batch.RunAsync(async (item, token) =>
        {
            if (item.SourcePath == first) return await SaveBatchItemAsync(item, token);
            using var next = await PandocConverter.ConvertAsync(pandoc, item.SourcePath, token);
            var conflicts = batch.FindOutputConflicts(next, item.Destination!);
            Assert.Contains(item.Destination!, conflicts);
            Assert.Contains(conflicts, path => path.Contains(".assets" + Path.DirectorySeparatorChar));
            Assert.Empty(batch.FindOutputConflicts(next, Path.Combine(otherFolder, "different.md")));
            return BatchConversionOutcome.Skipped("Choose a different destination.");
        }, CancellationToken.None);
        Assert.Equal(ConversionItemStatus.Skipped, batch.Items[1].Status);
        Assert.Contains("# Heading", await File.ReadAllTextAsync(batch.Items[0].Result!.Destination!));
        Assert.Single(batch.Items[0].Preview!.Images);
        batch.Clear();
    }

    private async Task<BatchConversionOutcome> SaveBatchItemAsync(ConversionItem item, CancellationToken token)
    {
        var next = await PandocConverter.ConvertAsync(pandoc, item.SourcePath, token);
        try
        {
            var preview = next.Render();
            var snapshot = await ResultSaver.CaptureSnapshotAsync(next, item.Destination!, token);
            await ResultSaver.SaveAsync(next, item.Destination!, snapshot, token);
            return BatchConversionOutcome.Saved(next, preview);
        }
        catch
        {
            next.Dispose();
            throw;
        }
    }

    private async Task<string> CreateSourceAsync()
    {
        var image = Path.Combine(root, "image.png");
        await File.WriteAllBytesAsync(image, Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jRZkAAAAASUVORK5CYII="));
        var markdown = Path.Combine(root, "input.md");
        await File.WriteAllTextAsync(markdown, "# Heading\n\n![Picture](image.png)\n");
        var docx = Path.Combine(root, "source.docx");
        var start = new ProcessStartInfo(pandoc) { WorkingDirectory = root, UseShellExecute = false, CreateNoWindow = true };
        foreach (var arg in new[] { markdown, "-o", docx }) start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        await process.WaitForExitAsync();
        Assert.Equal(0, process.ExitCode);
        return docx;
    }

    private async Task<string> CreateSourceWithoutImagesAsync()
    {
        var markdown = Path.Combine(root, "text-only.md");
        await File.WriteAllTextAsync(markdown, "# Text only\n\nNo embedded images.\n");
        var docx = Path.Combine(root, "text-only.docx");
        var start = new ProcessStartInfo(pandoc) { WorkingDirectory = root, UseShellExecute = false, CreateNoWindow = true };
        foreach (var arg in new[] { markdown, "-o", docx }) start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        await process.WaitForExitAsync();
        Assert.Equal(0, process.ExitCode);
        return docx;
    }

    public void Dispose()
    {
        for (var attempt = 0; ; attempt++)
        {
            try { Directory.Delete(root, true); return; }
            catch (UnauthorizedAccessException) when (attempt < 20) { Thread.Sleep(100); }
        }
    }
}
