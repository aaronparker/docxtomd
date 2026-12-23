using System.IO.Compression;
using System.Xml.Linq;

namespace DocxToMd.Core;

internal static class WordTitleText
{
    private static readonly XNamespace Word =
        "http://schemas.openxmlformats.org/wordprocessingml/2006/main";

    public static string? ReadFirstTitleText(string snapshot)
    {
        using var archive = ZipFile.OpenRead(snapshot);
        var stylesEntry = archive.GetEntry("word/styles.xml");
        var documentEntry = archive.GetEntry("word/document.xml");
        if (stylesEntry is null || documentEntry is null) return null;

        XDocument styles;
        using (var stream = stylesEntry.Open()) styles = XDocument.Load(stream);
        var titleStyleIds = styles.Root?.Elements(Word + "style")
            .Where(style =>
            {
                var id = (string?)style.Attribute(Word + "styleId");
                var name = (string?)style.Element(Word + "name")?.Attribute(Word + "val");
                return string.Equals(id, "Title", StringComparison.OrdinalIgnoreCase) ||
                       string.Equals(name, "Title", StringComparison.OrdinalIgnoreCase);
            })
            .Select(style => (string?)style.Attribute(Word + "styleId"))
            .Where(id => !string.IsNullOrEmpty(id))
            .Select(id => id!)
            .ToHashSet(StringComparer.OrdinalIgnoreCase)
            ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (titleStyleIds.Count == 0) return null;

        XDocument document;
        using (var stream = documentEntry.Open()) document = XDocument.Load(stream);
        foreach (var paragraph in document.Descendants(Word + "p"))
        {
            var styleId = (string?)paragraph.Element(Word + "pPr")?
                .Element(Word + "pStyle")?.Attribute(Word + "val");
            if (styleId is null || !titleStyleIds.Contains(styleId)) continue;
            var text = string.Concat(paragraph.Descendants(Word + "t").Select(element => element.Value));
            if (!string.IsNullOrWhiteSpace(text)) return text.Trim();
        }
        return null;
    }

    public static void Prepare(string snapshot)
    {
        using var archive = ZipFile.Open(snapshot, ZipArchiveMode.Update);
        var stylesEntry = archive.GetEntry("word/styles.xml");
        var documentEntry = archive.GetEntry("word/document.xml");
        if (stylesEntry is null || documentEntry is null) return;

        XDocument styles;
        using (var stream = stylesEntry.Open()) styles = XDocument.Load(stream);
        var titleStyleIds = styles.Root?.Elements(Word + "style")
            .Where(style =>
            {
                var id = (string?)style.Attribute(Word + "styleId");
                var name = (string?)style.Element(Word + "name")?.Attribute(Word + "val");
                return string.Equals(id, "Title", StringComparison.OrdinalIgnoreCase) ||
                       string.Equals(name, "Title", StringComparison.OrdinalIgnoreCase);
            })
            .Select(style => (string?)style.Attribute(Word + "styleId"))
            .Where(id => !string.IsNullOrEmpty(id))
            .Select(id => id!)
            .ToHashSet(StringComparer.OrdinalIgnoreCase)
            ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (titleStyleIds.Count == 0) return;

        XDocument document;
        using (var stream = documentEntry.Open()) document = XDocument.Load(stream);
        var changed = false;
        foreach (var paragraph in document.Descendants(Word + "p"))
        {
            var style = paragraph.Element(Word + "pPr")?.Element(Word + "pStyle");
            var styleId = (string?)style?.Attribute(Word + "val");
            if (styleId is null || !titleStyleIds.Contains(styleId)) continue;
            style!.Remove();
            if (!paragraph.Element(Word + "pPr")!.Elements().Any())
                paragraph.Element(Word + "pPr")!.Remove();
            changed = true;
        }

        if (!changed) return;
        documentEntry.Delete();
        using var output = archive.CreateEntry("word/document.xml").Open();
        document.Save(output);
    }
}
