using System.IO.Compression;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace DocxToMd.Core;

internal static class WordFloatingObjects
{
    private static readonly XNamespace MarkupCompatibility = "http://schemas.openxmlformats.org/markup-compatibility/2006";
    private static readonly XNamespace Vml = "urn:schemas-microsoft-com:vml";
    private static readonly HashSet<string> VmlShapes =
        ["shape", "rect", "roundrect", "oval", "line", "polyline", "arc", "curve", "group"];

    public static string Prepare(string snapshot)
    {
        var changed = new Dictionary<string, XDocument>(StringComparer.Ordinal);
        var warnings = new List<string>();
        using (var archive = ZipFile.OpenRead(snapshot))
        {
            foreach (var path in new[] { "word/document.xml", "word/footnotes.xml", "word/endnotes.xml" })
            {
                var entry = archive.GetEntry(path);
                if (entry is null) continue;
                XDocument document;
                using (var stream = entry.Open()) document = XDocument.Load(stream, LoadOptions.PreserveWhitespace);
                if (document.Root is null) continue;
                var word = document.Root.Name.Namespace;
                XNamespace drawing = word.NamespaceName == "http://purl.oclc.org/ooxml/wordprocessingml/main"
                    ? "http://purl.oclc.org/ooxml/drawingml/wordprocessingDrawing"
                    : "http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing";
                if (Normalize(document, word, drawing, warnings)) changed.Add(path, document);
            }
        }

        if (changed.Count > 0)
        {
            using var archive = ZipFile.Open(snapshot, ZipArchiveMode.Update);
            foreach (var (path, document) in changed)
            {
                archive.GetEntry(path)!.Delete();
                using var output = archive.CreateEntry(path).Open();
                document.Save(output, SaveOptions.DisableFormatting);
            }
        }
        return string.Join(Environment.NewLine, warnings.Distinct());
    }

    private static bool Normalize(XDocument document, XNamespace word, XNamespace drawing, List<string> warnings)
    {
        var changed = false;
        var alternateName = MarkupCompatibility + "AlternateContent";
        while (true)
        {
            var alternate = document.Descendants(alternateName).FirstOrDefault(element =>
                !element.Ancestors(alternateName).Any() &&
                (element.Descendants(drawing + "anchor").Any() || element.Descendants().Any(IsFloatingVml)));
            if (alternate is null) break;
            var branches = alternate.Elements()
                .Where(element => element.Name == MarkupCompatibility + "Choice" ||
                                  element.Name == MarkupCompatibility + "Fallback").ToArray();
            var branch = branches.FirstOrDefault(element => HasConvertibleContent(element, word, drawing))
                         ?? branches.FirstOrDefault();
            if (branch is null)
            {
                warnings.Add("A floating object has no supported alternate representation.");
                alternate.Remove();
            }
            else
            {
                alternate.ReplaceWith(branch.Nodes().ToArray());
            }
            changed = true;
        }

        var ignored = new HashSet<XElement>();
        while (true)
        {
            var anchor = document.Descendants(drawing + "anchor")
                .FirstOrDefault(element => !ignored.Contains(element) && !IsPicture(element));
            if (anchor is null) break;
            var container = anchor.Ancestors(word + "drawing").FirstOrDefault();
            if (container?.Parent?.Name != word + "r")
            {
                warnings.Add("A floating object could not be placed inline because its structure is unsupported.");
                ignored.Add(anchor);
                continue;
            }

            var description = AnchorDescription(anchor, drawing);
            var graphicData = GraphicData(anchor);
            var graphicUri = graphicData?.Attribute("uri")?.Value;
            if (graphicData is not null &&
                (graphicUri?.EndsWith("/wordprocessingGroup", StringComparison.Ordinal) == true ||
                 graphicUri?.EndsWith("/wordprocessingCanvas", StringComparison.Ordinal) == true))
            {
                ReplaceRunChild(container, InlineGroup(anchor, graphicData, word, drawing, warnings), word);
                changed = true;
                continue;
            }
            var textBoxes = anchor.Descendants(word + "txbxContent")
                .Where(box => !box.Ancestors(word + "txbxContent").Any()).ToArray();
            var content = InlineTextBoxes(textBoxes, word).ToList();
            var simpleTextBox = graphicData?.Attribute("uri")?.Value.EndsWith("/wordprocessingShape", StringComparison.Ordinal) == true;
            var visibleText = DrawingText(anchor, word);
            if (visibleText is not null) content.Add(visibleText);
            if (content.Count == 0 || !simpleTextBox || visibleText is not null)
            {
                content.Add(Placeholder(word, description));
                warnings.Add(Warning(description));
            }
            if (textBoxes.Any(box => box.Descendants(word + "tbl").Any()))
                warnings.Add("A table inside a floating text box was flattened to inline text.");
            ReplaceRunChild(container, content, word);
            changed = true;
        }

        var groups = document.Descendants(word + "pict")
            .Where(container => container.Elements(Vml + "group").Any(IsFloatingVml)).ToArray();
        foreach (var container in groups)
        {
            if (container.Parent?.Name != word + "r" ||
                container.Elements().Any(element => !IsVmlShape(element) && element.Name != Vml + "shapetype"))
            {
                warnings.Add("A floating group could not be placed inline because its structure is unsupported.");
                continue;
            }
            ReplaceRunChild(container, InlineLegacyGroup(container, word, warnings), word);
            changed = true;
        }

        var containers = document.Descendants()
            .Where(element => (element.Name == word + "pict" || element.Name == word + "object") &&
                              !element.Ancestors(word + "object").Any()).ToArray();
        foreach (var container in containers)
        {
            var unsupported = container.Descendants().Where(IsFloatingVml)
                .Where(shape => !shape.Descendants().Any(IsVmlShape) &&
                                !shape.Descendants(Vml + "imagedata").Any() &&
                                !shape.Descendants(word + "txbxContent").Any()).ToArray();
            if (unsupported.Length == 0) continue;
            if (container.Parent?.Name != word + "r")
            {
                warnings.Add("A floating object could not be placed inline because its structure is unsupported.");
                continue;
            }

            var replacement = new List<XElement>();
            if (container.Descendants(Vml + "imagedata").Any() || container.Descendants(word + "txbxContent").Any())
                replacement.Add(new XElement(word + "r", new XElement(container)));
            foreach (var shape in unsupported)
            {
                var description = Description(shape);
                replacement.Add(Placeholder(word, description));
                warnings.Add(Warning(description));
            }
            ReplaceRunChild(container, replacement, word);
            changed = true;
        }
        return changed;
    }

    private static bool HasConvertibleContent(XElement branch, XNamespace word, XNamespace drawing) =>
        branch.Descendants(word + "txbxContent").Any() ||
        branch.Descendants(Vml + "imagedata").Any() ||
        branch.Descendants(drawing + "anchor").Any(IsPicture);

    private static XElement? GraphicData(XElement anchor) =>
        anchor.Elements().FirstOrDefault(element => element.Name.LocalName == "graphic")?
            .Elements().FirstOrDefault(element => element.Name.LocalName == "graphicData");

    private static bool IsPicture(XElement anchor) =>
        GraphicData(anchor)?.Attribute("uri")?.Value.EndsWith("/picture", StringComparison.Ordinal) == true;

    private static IEnumerable<XElement> InlineGroup(XElement anchor, XElement graphicData,
        XNamespace word, XNamespace drawing, List<string> warnings)
    {
        var strict = word.NamespaceName == "http://purl.oclc.org/ooxml/wordprocessingml/main";
        XNamespace picture = strict ? "http://purl.oclc.org/ooxml/drawingml/picture"
            : "http://schemas.openxmlformats.org/drawingml/2006/picture";
        XNamespace graphic = strict ? "http://purl.oclc.org/ooxml/drawingml/main"
            : "http://schemas.openxmlformats.org/drawingml/2006/main";
        XNamespace shape = "http://schemas.microsoft.com/office/word/2010/wordprocessingShape";
        XNamespace group = "http://schemas.microsoft.com/office/word/2010/wordprocessingGroup";
        XNamespace canvas = "http://schemas.microsoft.com/office/word/2010/wordprocessingCanvas";
        bool IsMember(XElement element) =>
            element.Name == picture + "pic" || element.Name == shape + "wsp" ||
            ((element.Name.Namespace == group || element.Name.Namespace == canvas || element.Name.Namespace == graphic) &&
             element.Name.LocalName is "sp" or "cxnSp" or "graphicFrame" or "contentPart");
        var members = graphicData.Descendants()
            .Where(IsMember)
            .Where(element => !element.Ancestors().TakeWhile(parent => parent != graphicData)
                .Any(IsMember))
            .ToArray();
        if (members.Length == 0)
        {
            var description = AnchorDescription(anchor, drawing);
            warnings.Add(Warning(description));
            yield return Placeholder(word, description);
            yield break;
        }

        var first = true;
        foreach (var member in members)
        {
            if (!first) yield return new XElement(word + "r", new XElement(word + "t",
                new XAttribute(XNamespace.Xml + "space", "preserve"), " "));
            first = false;
            if (member.Name == picture + "pic")
            {
                var extent = anchor.Element(drawing + "extent");
                var properties = anchor.Element(drawing + "docPr");
                if (extent is null || properties is null)
                {
                    var description = AnchorDescription(anchor, drawing);
                    warnings.Add(Warning(description));
                    yield return Placeholder(word, description);
                    continue;
                }
                yield return new XElement(word + "r", new XElement(word + "drawing",
                    new XElement(drawing + "inline", new XElement(extent), new XElement(properties),
                        new XElement(drawing + "cNvGraphicFramePr"),
                        new XElement(graphic + "graphic", new XElement(graphic + "graphicData",
                            new XAttribute("uri", picture.NamespaceName), new XElement(member))))));
            }
            else if (member.Name == shape + "wsp")
            {
                var boxes = member.Descendants(word + "txbxContent").ToArray();
                var contents = InlineTextBoxes(boxes, word).ToArray();
                foreach (var content in contents) yield return content;
                if (boxes.Any(box => box.Descendants(word + "tbl").Any()))
                    warnings.Add("A table inside a floating text box was flattened to inline text.");
                var visibleText = DrawingText(member, word);
                if (visibleText is not null) yield return visibleText;
                if (contents.Length == 0 || visibleText is not null)
                {
                    var properties = member.Descendants().FirstOrDefault(element => element.Name.LocalName == "cNvPr");
                    var description = Description(properties);
                    warnings.Add(Warning(description));
                    yield return Placeholder(word, description);
                }
            }
            else
            {
                var visibleText = DrawingText(member, word);
                if (visibleText is not null) yield return visibleText;
                var properties = member.Descendants().FirstOrDefault(element => element.Name.LocalName == "cNvPr");
                var description = Description(properties);
                warnings.Add(Warning(description));
                yield return Placeholder(word, description);
            }
        }
    }

    private static bool IsVmlShape(XElement element) =>
        element.Name.Namespace == Vml && VmlShapes.Contains(element.Name.LocalName);

    private static bool IsFloatingVml(XElement element) =>
        IsVmlShape(element) && element.AncestorsAndSelf().Where(IsVmlShape)
            .Any(shape => Regex.IsMatch((string?)shape.Attribute("style") ?? "",
                @"(?:^|;)\s*position\s*:\s*absolute\s*(?:;|$)",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant));

    private static IEnumerable<XElement> InlineLegacyGroup(XElement container, XNamespace word, List<string> warnings)
    {
        var definitions = container.Elements(Vml + "shapetype").ToArray();
        var members = container.Elements().Where(IsVmlShape)
            .SelectMany(element => element.Name == Vml + "group"
                ? element.Descendants().Where(IsVmlShape).Where(shape => !shape.Descendants().Any(IsVmlShape))
                : [element])
            .ToArray();
        if (members.Length == 0)
        {
            warnings.Add(Warning(""));
            yield return Placeholder(word, "");
            yield break;
        }

        var first = true;
        foreach (var member in members)
        {
            if (!first) yield return new XElement(word + "r", new XElement(word + "t",
                new XAttribute(XNamespace.Xml + "space", "preserve"), " "));
            first = false;
            var hasImage = member.Descendants(Vml + "imagedata").Any();
            var boxes = member.Descendants(word + "txbxContent").ToArray();
            if (hasImage)
            {
                var image = new XElement(member);
                image.Descendants(Vml + "textbox").Remove();
                yield return new XElement(word + "r", new XElement(word + "pict",
                    definitions.Select(definition => new XElement(definition)), image));
            }
            var content = InlineTextBoxes(boxes, word).ToArray();
            foreach (var element in content) yield return element;
            if (boxes.Any(box => box.Descendants(word + "tbl").Any()))
                warnings.Add("A table inside a floating text box was flattened to inline text.");
            if (!hasImage && content.Length == 0)
            {
                var description = Description(member);
                warnings.Add(Warning(description));
                yield return Placeholder(word, description);
            }
        }
    }

    private static IEnumerable<XElement> InlineTextBoxes(IEnumerable<XElement> boxes, XNamespace word)
    {
        var first = true;
        foreach (var box in boxes)
        foreach (var paragraph in box.Descendants(word + "p")
                     .Where(element => element.Ancestors(word + "txbxContent").FirstOrDefault() == box))
        {
            var content = paragraph.Elements().Where(element => element.Name != word + "pPr").ToArray();
            if (content.Length == 0) continue;
            if (!first) yield return new XElement(word + "r", new XElement(word + "br"));
            foreach (var element in content) yield return new XElement(element);
            first = false;
        }
    }

    private static XElement? DrawingText(XElement element, XNamespace word)
    {
        var text = string.Join(" ", element.Descendants()
            .Where(item => item.Name.LocalName == "t" &&
                           (item.Name.NamespaceName == "http://schemas.openxmlformats.org/drawingml/2006/main" ||
                            item.Name.NamespaceName == "http://purl.oclc.org/ooxml/drawingml/main") &&
                           !item.Ancestors(word + "txbxContent").Any())
            .Select(item => item.Value).Where(value => !string.IsNullOrWhiteSpace(value)));
        return text.Length == 0 ? null : new XElement(word + "r",
            new XElement(word + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), text + " "));
    }

    private static string Description(XElement? element)
    {
        if (element is null) return "";
        foreach (var name in new[] { "descr", "alt", "title", "name" })
        {
            var value = element.Attributes().FirstOrDefault(attribute => attribute.Name.LocalName == name)?.Value.Trim();
            if (!string.IsNullOrEmpty(value)) return value;
        }
        return "";
    }

    private static string AnchorDescription(XElement anchor, XNamespace drawing)
    {
        var properties = anchor.Descendants()
            .Where(element => element.Name == drawing + "docPr" || element.Name.LocalName == "cNvPr")
            .ToArray();
        foreach (var name in new[] { "descr", "alt", "title", "name" })
        foreach (var element in properties)
        {
            var value = element.Attributes().FirstOrDefault(attribute => attribute.Name.LocalName == name)?.Value.Trim();
            if (!string.IsNullOrEmpty(value)) return value;
        }
        return "";
    }

    private static XElement Placeholder(XNamespace word, string description) =>
        new(word + "r", new XElement(word + "t",
            new XAttribute(XNamespace.Xml + "space", "preserve"),
            description.Length == 0 ? "[Floating object]" : $"[Floating object: {description}]"));

    private static string Warning(string description) => description.Length == 0
        ? "A floating object could not be converted; no description was available."
        : $"The floating object \"{description}\" could not be converted and is represented by its description.";

    private static void ReplaceRunChild(XElement child, IEnumerable<XElement> replacements, XNamespace word)
    {
        var run = child.Parent!;
        var properties = run.Element(word + "rPr");
        var before = run.Elements().TakeWhile(element => element != child).Where(element => element != properties).ToArray();
        var after = run.Elements().SkipWhile(element => element != child).Skip(1).ToArray();
        var result = new List<XElement>();
        if (before.Length > 0) result.Add(CloneRun(run, properties, before));
        result.AddRange(replacements);
        if (after.Length > 0) result.Add(CloneRun(run, properties, after));
        run.ReplaceWith(result);
    }

    private static XElement CloneRun(XElement run, XElement? properties, IEnumerable<XElement> content) =>
        new(run.Name, run.Attributes(), properties is null ? null : new XElement(properties),
            content.Select(element => new XElement(element)));
}
