using System.Globalization;
using System.IO.Compression;
using System.Xml.Linq;

namespace DocxToMd.Core;

public static class DocumentPropertiesPackage
{
    private static readonly XNamespace Cp = "http://schemas.openxmlformats.org/package/2006/metadata/core-properties";
    private static readonly XNamespace Dc = "http://purl.org/dc/elements/1.1/";
    private static readonly XNamespace Dcterms = "http://purl.org/dc/terms/";
    private static readonly XNamespace Ep = "http://schemas.openxmlformats.org/officeDocument/2006/extended-properties";
    private static readonly XNamespace Custom = "http://schemas.openxmlformats.org/officeDocument/2006/custom-properties";
    private static readonly XNamespace Vt = "http://schemas.openxmlformats.org/officeDocument/2006/docPropsVTypes";
    private static readonly XNamespace ContentTypes = "http://schemas.openxmlformats.org/package/2006/content-types";
    private static readonly XNamespace Relationships = "http://schemas.openxmlformats.org/package/2006/relationships";
    private const string CoreContentType = "application/vnd.openxmlformats-package.core-properties+xml";
    private const string AppContentType = "application/vnd.openxmlformats-officedocument.extended-properties+xml";
    private const string CustomContentType = "application/vnd.openxmlformats-officedocument.custom-properties+xml";
    private const string CoreRelationship =
        "http://schemas.openxmlformats.org/package/2006/relationships/metadata/core-properties";
    private const string AppRelationship =
        "http://schemas.openxmlformats.org/officeDocument/2006/relationships/extended-properties";
    private const string CustomRelationship =
        "http://schemas.openxmlformats.org/officeDocument/2006/relationships/custom-properties";

    public static DocumentProperties Read(string path)
    {
        var result = new DocumentProperties();
        using var archive = ZipFile.OpenRead(path);

        var core = archive.GetEntry("docProps/core.xml");
        if (core is not null)
        {
            var xml = XDocument.Load(core.Open());
            SetRead(xml, Dc + "title", "title", result);
            SetRead(xml, Dc + "creator", "author", result);
            SetRead(xml, Dc + "subject", "subject", result);
            SetRead(xml, Cp + "category", "category", result);
            SetRead(xml, Cp + "keywords", "keywords", result);
            SetRead(xml, Dc + "description", "comments", result);
        }

        var app = archive.GetEntry("docProps/app.xml");
        if (app is not null)
        {
            var xml = XDocument.Load(app.Open());
            SetRead(xml, Ep + "Manager", "manager", result);
            SetRead(xml, Ep + "Company", "company", result);
            SetRead(xml, Ep + "HyperlinkBase", "link_base", result);
            SetRead(xml, Ep + "Template", "template", result);
        }

        var customEntry = archive.GetEntry("docProps/custom.xml");
        if (customEntry is not null)
        {
            var xml = XDocument.Load(customEntry.Open());
            foreach (var property in xml.Descendants(Custom + "property"))
            {
                var name = (string?)property.Attribute("name");
                if (string.IsNullOrEmpty(name)) continue;
                result.Custom[name] = ReadCustom(property);
            }
        }
        return result;
    }

    public static void Write(string path, DocumentProperties properties)
    {
        using var archive = ZipFile.Open(path, ZipArchiveMode.Update);
        WriteCore(archive, properties);
        WriteApp(archive, properties);
        WriteCustom(archive, properties);
    }

    private static void SetRead(XDocument xml, XName name, string key, DocumentProperties result)
    {
        var value = xml.Root?.Element(name)?.Value;
        if (!string.IsNullOrEmpty(value)) result.BuiltIn[key] = value;
    }

    private static TypedCustomProperty ReadCustom(XElement property)
    {
        var name = (string?)property.Attribute("name") ?? "<unnamed>";
        var value = property.Elements().SingleOrDefault();
        if (value is null) throw new InvalidDataException($"Custom property '{name}' has no Word value.");
        try
        {
            return value.Name switch
            {
                var n when n == Vt + "lpwstr" => new TypedCustomProperty("text", value.Value),
                var n when n == Vt + "bool" => new TypedCustomProperty("boolean",
                    System.Xml.XmlConvert.ToBoolean(value.Value)),
                var n when n == Vt + "i1" => new TypedCustomProperty("i1", sbyte.Parse(value.Value, CultureInfo.InvariantCulture)),
                var n when n == Vt + "i2" => new TypedCustomProperty("i2", short.Parse(value.Value, CultureInfo.InvariantCulture)),
                var n when n == Vt + "i4" => new TypedCustomProperty("i4", int.Parse(value.Value, CultureInfo.InvariantCulture)),
                var n when n == Vt + "i8" => new TypedCustomProperty("i8", long.Parse(value.Value, CultureInfo.InvariantCulture)),
                var n when n == Vt + "r4" => new TypedCustomProperty("r4", float.Parse(value.Value, CultureInfo.InvariantCulture)),
                var n when n == Vt + "r8" => new TypedCustomProperty("r8", double.Parse(value.Value, CultureInfo.InvariantCulture)),
                var n when n == Vt + "decimal" => new TypedCustomProperty("decimal",
                    decimal.Parse(value.Value, CultureInfo.InvariantCulture)),
                var n when n == Vt + "cy" => new TypedCustomProperty("cy",
                    decimal.Parse(value.Value, CultureInfo.InvariantCulture)),
                var n when n == Vt + "filetime" =>
                    new TypedCustomProperty("datetime",
                        DateTimeOffset.Parse(value.Value, CultureInfo.InvariantCulture,
                            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal)),
                _ => throw new InvalidDataException(
                    $"Custom property '{name}' uses unsupported Word type '{value.Name.LocalName}'.")
            };
        }
        catch (Exception ex) when (ex is FormatException or OverflowException)
        {
            throw new InvalidDataException($"Custom property '{name}' contains an incompatible Word value.", ex);
        }
    }

    private static void WriteCore(ZipArchive archive, DocumentProperties properties)
    {
        var entry = archive.GetEntry("docProps/core.xml");
        var created = entry is null;
        XDocument xml;
        if (entry is null)
        {
            xml = new XDocument(new XElement(Cp + "coreProperties"));
            entry = archive.CreateEntry("docProps/core.xml");
        }
        else using (var stream = entry.Open()) xml = XDocument.Load(stream);

        SetWrite(xml, Dc + "title", "title", properties);
        SetWrite(xml, Dc + "creator", "author", properties);
        SetWrite(xml, Dc + "subject", "subject", properties);
        SetWrite(xml, Cp + "category", "category", properties);
        SetWrite(xml, Cp + "keywords", "keywords", properties);
        SetWrite(xml, Dc + "description", "comments", properties);
        ReplaceEntry(entry, archive, xml);
        if (created) RegisterPropertyPart(archive, "docProps/core.xml", CoreContentType, CoreRelationship);
    }

    private static void WriteApp(ZipArchive archive, DocumentProperties properties)
    {
        var entry = archive.GetEntry("docProps/app.xml");
        var created = entry is null;
        XDocument xml;
        if (entry is null)
        {
            xml = new XDocument(new XElement(Ep + "Properties"));
            entry = archive.CreateEntry("docProps/app.xml");
        }
        else using (var stream = entry.Open()) xml = XDocument.Load(stream);

        SetWrite(xml, Ep + "Manager", "manager", properties);
        SetWrite(xml, Ep + "Company", "company", properties);
        SetWrite(xml, Ep + "HyperlinkBase", "link_base", properties);
        SetWrite(xml, Ep + "Template", "template", properties);
        ReplaceEntry(entry, archive, xml);
        if (created) RegisterPropertyPart(archive, "docProps/app.xml", AppContentType, AppRelationship);
    }

    private static void SetWrite(XDocument xml, XName name, string key, DocumentProperties properties)
    {
        var element = xml.Root?.Element(name);
        if (properties.BuiltIn.TryGetValue(key, out var value) &&
            value is not null && !string.IsNullOrEmpty(value))
        {
            if (element is null) xml.Root!.Add(new XElement(name, value));
            else element.Value = value;
        }
        else element?.Remove();
    }

    private static void WriteCustom(ZipArchive archive, DocumentProperties properties)
    {
        var entry = archive.GetEntry("docProps/custom.xml");
        XDocument xml;
        if (properties.Custom.Count == 0)
        {
            if (entry is not null)
            {
                entry.Delete();
                UnregisterCustomPropertyPart(archive);
            }
            return;
        }
        xml = new XDocument(new XElement(Custom + "Properties",
            new XAttribute(XNamespace.Xmlns + "vt", Vt)));
        var pid = 2;
        foreach (var pair in properties.Custom)
        {
            xml.Root!.Add(new XElement(Custom + "property",
                new XAttribute("fmtid", "{D5CDD505-2E9C-101B-9397-08002B2CF9AE}"),
                new XAttribute("pid", pid++.ToString(CultureInfo.InvariantCulture)),
                new XAttribute("name", pair.Key),
                WriteCustomValue(pair.Value)));
        }
        entry?.Delete();
        using (var stream = archive.CreateEntry("docProps/custom.xml").Open())
            xml.Save(stream);
        if (entry is null)
            RegisterPropertyPart(archive, "docProps/custom.xml", CustomContentType, CustomRelationship);
    }

    private static void RegisterPropertyPart(
        ZipArchive archive, string partName, string contentType, string relationshipType)
    {
        var rootedPartName = "/" + partName;
        UpdateXmlEntry(archive, "[Content_Types].xml",
            new XDocument(new XElement(ContentTypes + "Types")), xml =>
            {
                if (!xml.Root!.Elements(ContentTypes + "Override")
                        .Any(element => (string?)element.Attribute("PartName") == rootedPartName))
                    xml.Root.Add(new XElement(ContentTypes + "Override",
                        new XAttribute("PartName", rootedPartName),
                        new XAttribute("ContentType", contentType)));
            });

        UpdateXmlEntry(archive, "_rels/.rels",
            new XDocument(new XElement(Relationships + "Relationships")), xml =>
            {
                if (xml.Root!.Elements(Relationships + "Relationship").Any(element =>
                        (string?)element.Attribute("Type") == relationshipType &&
                        ((string?)element.Attribute("Target") == partName ||
                         (string?)element.Attribute("Target") == rootedPartName)))
                    return;

                var existingIds = xml.Root.Elements(Relationships + "Relationship")
                    .Select(element => (string?)element.Attribute("Id"))
                    .Where(id => id is not null)
                    .ToHashSet(StringComparer.Ordinal);
                var idNumber = 1;
                string id;
                do id = "rId" + idNumber++.ToString(CultureInfo.InvariantCulture);
                while (existingIds.Contains(id));
                xml.Root.Add(new XElement(Relationships + "Relationship",
                    new XAttribute("Id", id),
                    new XAttribute("Type", relationshipType),
                    new XAttribute("Target", partName)));
            });
    }

    private static void UnregisterCustomPropertyPart(ZipArchive archive)
    {
        UpdateXmlEntryIfPresent(archive, "[Content_Types].xml", xml =>
        {
            xml.Root?.Elements(ContentTypes + "Override")
                .Where(element => (string?)element.Attribute("PartName") == "/docProps/custom.xml")
                .Remove();
        });
        UpdateXmlEntryIfPresent(archive, "_rels/.rels", xml =>
        {
            xml.Root?.Elements(Relationships + "Relationship")
                .Where(element =>
                    (string?)element.Attribute("Type") == CustomRelationship &&
                    ((string?)element.Attribute("Target") == "docProps/custom.xml" ||
                     (string?)element.Attribute("Target") == "/docProps/custom.xml"))
                .Remove();
        });
    }

    private static void UpdateXmlEntry(
        ZipArchive archive, string entryName, XDocument initialDocument, Action<XDocument> update)
    {
        var entry = archive.GetEntry(entryName);
        XDocument xml;
        if (entry is null)
        {
            xml = initialDocument;
        }
        else
        {
            using var stream = entry.Open();
            xml = XDocument.Load(stream);
        }
        update(xml);
        entry?.Delete();
        using var output = archive.CreateEntry(entryName).Open();
        xml.Save(output);
    }

    private static void UpdateXmlEntryIfPresent(
        ZipArchive archive, string entryName, Action<XDocument> update)
    {
        var entry = archive.GetEntry(entryName);
        if (entry is null) return;
        XDocument xml;
        using (var stream = entry.Open()) xml = XDocument.Load(stream);
        update(xml);
        entry.Delete();
        using var output = archive.CreateEntry(entryName).Open();
        xml.Save(output);
    }

    private static XElement WriteCustomValue(TypedCustomProperty property)
    {
        var (name, text) = property.Type switch
        {
            "text" => (Vt + "lpwstr", (string)property.Value),
            "boolean" => (Vt + "bool", (bool)property.Value ? "true" : "false"),
            "i1" => (Vt + "i1", ((sbyte)property.Value).ToString(CultureInfo.InvariantCulture)),
            "i2" => (Vt + "i2", ((short)property.Value).ToString(CultureInfo.InvariantCulture)),
            "i4" => (Vt + "i4", ((int)property.Value).ToString(CultureInfo.InvariantCulture)),
            "i8" => (Vt + "i8", ((long)property.Value).ToString(CultureInfo.InvariantCulture)),
            "r4" => (Vt + "r4", ((float)property.Value).ToString("R", CultureInfo.InvariantCulture)),
            "r8" => (Vt + "r8", ((double)property.Value).ToString("R", CultureInfo.InvariantCulture)),
            "decimal" => (Vt + "decimal", ((decimal)property.Value).ToString(CultureInfo.InvariantCulture)),
            "cy" => (Vt + "cy", ((decimal)property.Value).ToString(CultureInfo.InvariantCulture)),
            "datetime" => (Vt + "filetime",
                ((DateTimeOffset)property.Value).UtcDateTime.ToString("O", CultureInfo.InvariantCulture)),
            _ => throw new InvalidDataException($"Unsupported custom property type '{property.Type}'.")
        };
        return new XElement(name, text);
    }

    private static void ReplaceEntry(ZipArchiveEntry entry, ZipArchive archive, XDocument xml)
    {
        entry.Delete();
        using var stream = archive.CreateEntry(entry.FullName).Open();
        xml.Save(stream);
    }
}
