using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Markdig;
using Markdig.Renderers.Html;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace DocxToMd.Core;

internal sealed class WordTableOfContents
{
    private readonly List<Toc> tables = [];
    private readonly List<string> warnings = [];
    private readonly Dictionary<string, XElement> bookmarks = new(StringComparer.Ordinal);
    private readonly List<XElement> paragraphs = [];
    private readonly Dictionary<string, int> styles = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> headingStyles = new(StringComparer.Ordinal);
    private XNamespace word = XNamespace.None;

    private sealed class Field
    {
        public StringBuilder Instruction { get; } = new();
        public Toc? Toc { get; set; }
    }

    private sealed class Toc
    {
        public List<Entry> Entries { get; } = [];
        public bool Complete { get; set; }
        public bool Unsupported { get; set; }
    }

    private sealed class Entry(XElement paragraph, int level)
    {
        public XElement Paragraph { get; } = paragraph;
        public int Level { get; } = level;
        public StringBuilder Title { get; } = new();
        public string? Anchor { get; set; }
        public bool AfterTab { get; set; }
        public string Start { get; } = "DOCXTOMDTOCSTART" + Guid.NewGuid().ToString("N").ToUpperInvariant();
        public string End { get; } = "DOCXTOMDTOCEND" + Guid.NewGuid().ToString("N").ToUpperInvariant();
    }

    public static WordTableOfContents Prepare(string snapshot)
    {
        var result = new WordTableOfContents();
        XDocument document;
        using (var archive = ZipFile.OpenRead(snapshot))
        {
            var documentEntry = archive.GetEntry("word/document.xml");
            if (documentEntry is null) return result;
            using (var stream = documentEntry.Open()) document = XDocument.Load(stream, LoadOptions.PreserveWhitespace);
            if (document.Root is null) return result;
            result.word = document.Root.Name.Namespace;
            result.ReadStyles(archive);
            result.FindTables(document);
        }
        if (!result.tables.Any(table => table.Complete && !table.Unsupported && table.Entries.Count > 0))
            return result;

        foreach (var entry in result.tables.Where(table => table.Complete && !table.Unsupported)
                     .SelectMany(table => table.Entries))
        {
            var start = result.Run(entry.Start);
            var properties = entry.Paragraph.Element(result.word + "pPr");
            if (properties is null) entry.Paragraph.AddFirst(start);
            else properties.AddAfterSelf(start);
            entry.Paragraph.Add(result.Run(entry.End));
        }

        using var editable = ZipFile.Open(snapshot, ZipArchiveMode.Update);
        editable.GetEntry("word/document.xml")!.Delete();
        var replacement = editable.CreateEntry("word/document.xml");
        using (var stream = replacement.Open()) document.Save(stream, SaveOptions.DisableFormatting);
        return result;
    }

    private XElement Run(string text) => new(word + "r", new XElement(word + "t", text));

    private void ReadStyles(ZipArchive archive)
    {
        var entry = archive.GetEntry("word/styles.xml");
        if (entry is null) return;
        XDocument document;
        using (var stream = entry.Open()) document = XDocument.Load(stream);
        foreach (var style in document.Descendants(word + "style"))
        {
            var id = (string?)style.Attribute(word + "styleId");
            var name = (string?)style.Element(word + "name")?.Attribute(word + "val");
            if (id is null) continue;
            var match = Regex.Match(name ?? id, @"^toc\s*(\d+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            if (match.Success && int.TryParse(match.Groups[1].Value, out var level) && level is >= 1 and <= 9)
                styles[id] = level;
            match = Regex.Match(name ?? id, @"^heading\s*(\d+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            if (match.Success && int.TryParse(match.Groups[1].Value, out level) && level is >= 1 and <= 6)
                headingStyles[id] = level;
            else if (int.TryParse((string?)style.Element(word + "pPr")?.Element(word + "outlineLvl")?.Attribute(word + "val"), out level) &&
                     level is >= 0 and <= 5)
                headingStyles[id] = level + 1;
        }
    }

    private int Level(XElement paragraph)
    {
        var id = (string?)paragraph.Element(word + "pPr")?.Element(word + "pStyle")?.Attribute(word + "val");
        if (id is null) return 0;
        if (styles.TryGetValue(id, out var level)) return level;
        var match = Regex.Match(id, @"^toc\s*(\d+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return match.Success && int.TryParse(match.Groups[1].Value, out level) && level is >= 1 and <= 9 ? level : 0;
    }

    private void FindTables(XDocument document)
    {
        paragraphs.AddRange(document.Descendants(word + "p"));
        foreach (var bookmark in document.Descendants(word + "bookmarkStart"))
        {
            var name = (string?)bookmark.Attribute(word + "name");
            var targetParagraph = bookmark.Ancestors(word + "p").FirstOrDefault();
            if (name is not null && targetParagraph is not null) bookmarks.TryAdd(name, targetParagraph);
        }

        var fields = new Stack<Field>();
        var outsideText = new HashSet<XElement>();
        Toc? active = null;
        XElement? paragraph = null;

        void RecordPageReference(Field field)
        {
            if (active is null || paragraph is null) return;
            var match = Regex.Match(field.Instruction.ToString(), "^\\s*PAGEREF\\s+(?:\"([^\"]+)\"|(\\S+))",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            if (match.Success)
                GetEntry(active, paragraph).Anchor ??= match.Groups[1].Success
                    ? match.Groups[1].Value : match.Groups[2].Value;
            else active.Unsupported = true;
        }

        void Visit(XElement element)
        {
            var previousParagraph = paragraph;
            if (element.Name == word + "p") paragraph = element;

            var simple = element.Name == word + "fldSimple";
            if (simple)
            {
                var field = new Field();
                field.Instruction.Append((string?)element.Attribute(word + "instr"));
                fields.Push(field);
                if (active is null && IsToc(field.Instruction.ToString()))
                {
                    active = field.Toc = new Toc();
                    tables.Add(active);
                }
                else RecordPageReference(field);
            }
            else if (element.Name == word + "fldChar")
            {
                switch ((string?)element.Attribute(word + "fldCharType"))
                {
                    case "begin":
                        fields.Push(new Field());
                        break;
                    case "separate" when fields.Count > 0:
                        var field = fields.Peek();
                        if (active is null && IsToc(field.Instruction.ToString()))
                        {
                            active = field.Toc = new Toc();
                            tables.Add(active);
                        }
                        else RecordPageReference(field);
                        break;
                    case "end" when fields.Count > 0:
                        var ended = fields.Pop();
                        if (ended.Toc is not null)
                        {
                            ended.Toc.Complete = true;
                            active = null;
                        }
                        break;
                }
            }
            else if (element.Name == word + "instrText" && fields.Count > 0)
            {
                fields.Peek().Instruction.Append(element.Value);
            }
            else if (paragraph is not null && element.Name == word + "t")
            {
                if (active is null)
                {
                    if (!string.IsNullOrWhiteSpace(element.Value)) outsideText.Add(paragraph);
                }
                else if (fields.Count > 0 && fields.Peek().Toc == active)
                {
                    var entry = GetEntry(active, paragraph);
                    if (!entry.AfterTab) entry.Title.Append(element.Value);
                    var link = element.Ancestors(word + "hyperlink").FirstOrDefault();
                    entry.Anchor ??= (string?)link?.Attribute(word + "anchor");
                }
            }
            else if (paragraph is not null && active is not null && element.Name == word + "tab" &&
                     element.Parent?.Name == word + "r" &&
                     fields.Count > 0 && fields.Peek().Toc == active)
            {
                GetEntry(active, paragraph).AfterTab = true;
            }

            foreach (var child in element.Elements()) Visit(child);

            if (simple)
            {
                var ended = fields.Pop();
                if (ended.Toc is not null)
                {
                    ended.Toc.Complete = true;
                    active = null;
                }
            }
            paragraph = previousParagraph;
        }

        if (document.Root is not null) Visit(document.Root);
        foreach (var table in tables)
        {
            if (table.Entries.Count == 0)
            {
                table.Unsupported = true;
                warnings.Add("A Word table of contents has no saved entries to convert.");
            }
            else if (table.Unsupported || !table.Complete || table.Entries.Any(entry => entry.Level == 0 ||
                    string.IsNullOrWhiteSpace(entry.Title.ToString()) ||
                    outsideText.Contains(entry.Paragraph) || entry.Paragraph.Ancestors(word + "tbl").Any()) ||
                table.Entries.Select(entry => entry.Paragraph).Distinct().Count() != table.Entries.Count ||
                table.Entries.Any(entry => tables.Any(other => other != table &&
                    other.Entries.Any(item => item.Paragraph == entry.Paragraph))))
            {
                table.Unsupported = true;
                warnings.Add("A Word table of contents could not be converted because its field structure is unsupported.");
            }
        }
    }

    private Entry GetEntry(Toc table, XElement paragraph)
    {
        var entry = table.Entries.LastOrDefault(item => item.Paragraph == paragraph);
        if (entry is not null) return entry;
        entry = new Entry(paragraph, Level(paragraph));
        table.Entries.Add(entry);
        return entry;
    }

    private static bool IsToc(string instruction) =>
        Regex.IsMatch(instruction, @"^\s*TOC(?:\s|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public (string Text, string Warnings) Complete(string markdown, string pandocWarnings)
    {
        if (tables.Count == 0) return (markdown, pandocWarnings.Trim());
        var document = Markdown.Parse(markdown, DocumentLoader.Pipeline);
        var headings = document.Descendants<HeadingBlock>()
            .Select(heading => (Text: Normalize(InlineText(heading.Inline)), heading.Level, Id: heading.GetAttributes().Id))
            .Where(heading => heading.Id is not null)
            .ToArray();

        foreach (var table in tables.Where(table => table.Complete && !table.Unsupported))
        {
            var previousLevel = 1;
            foreach (var entry in table.Entries)
            {
                var start = markdown.IndexOf(entry.Start, StringComparison.Ordinal);
                var end = markdown.IndexOf(entry.End, StringComparison.Ordinal);
                if (start < 0 || end < start || markdown.IndexOf(entry.Start, start + entry.Start.Length, StringComparison.Ordinal) >= 0)
                    throw new InvalidDataException("Pandoc did not preserve a Word table of contents marker.");

                var level = Math.Min(entry.Level, previousLevel + 1);
                if (level != entry.Level) warnings.Add("A Word table of contents has skipped hierarchy levels.");
                previousLevel = level;
                var title = Escape(entry.Title.ToString().Trim());
                var target = Target(entry.Anchor, headings);
                if (target is null)
                    warnings.Add($"The table of contents entry \"{entry.Title.ToString().Trim()}\" has no usable heading target.");
                var item = new string(' ', (level - 1) * 2) + "- " +
                           (target is null ? title : $"[{title}](#{Uri.EscapeDataString(target)})");
                markdown = string.Concat(markdown.AsSpan(0, start), item, markdown.AsSpan(end + entry.End.Length));
            }
        }
        return (markdown, string.Join(Environment.NewLine,
            new[] { pandocWarnings.Trim() }.Concat(warnings.Distinct()).Where(warning => warning.Length > 0)));
    }

    private string? Target(string? anchor, (string Text, int Level, string? Id)[] headings)
    {
        if (anchor is null || !bookmarks.TryGetValue(anchor, out var target)) return null;
        var text = Normalize(string.Concat(target.Descendants(word + "t").Select(element => element.Value)));
        var style = (string?)target.Element(word + "pPr")?.Element(word + "pStyle")?.Attribute(word + "val");
        if (style is null || !headingStyles.TryGetValue(style, out var level)) return null;
        var matching = headings.Where(heading => heading.Text == text && heading.Level == level).ToArray();
        if (matching.Length == 0) return null;
        var sourceMatches = paragraphs.Where(paragraph =>
            (string?)paragraph.Element(word + "pPr")?.Element(word + "pStyle")?.Attribute(word + "val") == style &&
            Normalize(string.Concat(paragraph.Descendants(word + "t").Select(element => element.Value))) == text).ToArray();
        if (sourceMatches.Length != matching.Length) return null;
        var index = Array.IndexOf(sourceMatches, target);
        return index < 0 ? null : matching[index].Id;
    }

    private static string InlineText(ContainerInline? inline)
    {
        if (inline is null) return "";
        var text = new StringBuilder();
        foreach (var node in inline.Descendants())
        {
            if (node is LiteralInline literal) text.Append(literal.Content.ToString());
            else if (node is CodeInline code) text.Append(code.Content);
            else if (node is LineBreakInline) text.Append(' ');
        }
        return text.ToString();
    }

    private static string Normalize(string value) => Regex.Replace(value.Trim(), @"\s+", " ");

    private static string Escape(string value) =>
        Regex.Replace(value, @"[\\`*{}\[\]()#+\-.!_>]", @"\$&");
}
