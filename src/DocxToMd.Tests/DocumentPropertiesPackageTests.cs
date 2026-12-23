using System.IO.Compression;
using System.Xml.Linq;
using DocxToMd.Core;

namespace DocxToMd.Tests;

public sealed class DocumentPropertiesPackageTests : IDisposable
{
    private static readonly XNamespace ContentTypes =
        "http://schemas.openxmlformats.org/package/2006/content-types";
    private static readonly XNamespace Relationships =
        "http://schemas.openxmlformats.org/package/2006/relationships";
    private const string CoreRelationship =
        "http://schemas.openxmlformats.org/package/2006/relationships/metadata/core-properties";
    private const string AppRelationship =
        "http://schemas.openxmlformats.org/officeDocument/2006/relationships/extended-properties";
    private const string CustomRelationship =
        "http://schemas.openxmlformats.org/officeDocument/2006/relationships/custom-properties";

    private readonly string root = Path.Combine(Environment.CurrentDirectory, ".docxtomd-properties-" + Guid.NewGuid());
    private readonly string path;

    public DocumentPropertiesPackageTests()
    {
        Directory.CreateDirectory(root);
        path = Path.Combine(root, "properties.docx");
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        WriteEntry(archive, "[Content_Types].xml", new XDocument(
            new XElement(ContentTypes + "Types",
                new XElement(ContentTypes + "Default",
                    new XAttribute("Extension", "rels"),
                    new XAttribute("ContentType", "application/vnd.openxmlformats-package.relationships+xml")),
                new XElement(ContentTypes + "Override",
                    new XAttribute("PartName", "/word/document.xml"),
                    new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml")),
                new XElement(ContentTypes + "Override",
                    new XAttribute("PartName", "/docProps/core.xml"),
                    new XAttribute("ContentType", "application/vnd.openxmlformats-package.core-properties+xml"),
                    new XAttribute("keep", "existing")))));
        WriteEntry(archive, "_rels/.rels", new XDocument(
            new XElement(Relationships + "Relationships",
                new XElement(Relationships + "Relationship",
                    new XAttribute("Id", "existingCore"),
                    new XAttribute("Type", CoreRelationship),
                    new XAttribute("Target", "/docProps/core.xml"),
                    new XAttribute("keep", "existing")),
                new XElement(Relationships + "Relationship",
                    new XAttribute("Id", "unrelated"),
                    new XAttribute("Type", "urn:example:unrelated"),
                    new XAttribute("Target", "custom.xml")),
                new XElement(Relationships + "Relationship",
                    new XAttribute("Id", "otherCustom"),
                    new XAttribute("Type", CustomRelationship),
                    new XAttribute("Target", "/docProps/custom.xml")),
                new XElement(Relationships + "Relationship",
                    new XAttribute("Id", "customRelative"),
                    new XAttribute("Type", CustomRelationship),
                    new XAttribute("Target", "docProps/custom.xml")),
                new XElement(Relationships + "Relationship",
                    new XAttribute("Id", "customOther"),
                    new XAttribute("Type", CustomRelationship),
                    new XAttribute("Target", "docProps/other.xml")))));
        WriteEntry(archive, "word/document.xml", new XDocument(new XElement("document")));
    }

    [Fact]
    public void CreatesPropertyRegistrationsAndRemovesOnlyDeletedCustomRegistrations()
    {
        var properties = new DocumentProperties();
        properties.BuiltIn["title"] = "Example";
        properties.Custom["Label"] = new TypedCustomProperty("text", "kept until removed");

        DocumentPropertiesPackage.Write(path, properties);

        using (var archive = ZipFile.OpenRead(path))
        {
            var contentTypes = XDocument.Load(archive.GetEntry("[Content_Types].xml")!.Open());
            var overrides = contentTypes.Root!.Elements(ContentTypes + "Override").ToArray();
            Assert.Contains(overrides, element => (string?)element.Attribute("PartName") == "/word/document.xml");
            Assert.Equal(1, overrides.Count(element =>
                (string?)element.Attribute("PartName") == "/docProps/core.xml"));
            Assert.Equal("existing", overrides.Single(element =>
                (string?)element.Attribute("PartName") == "/docProps/core.xml").Attribute("keep")?.Value);
            Assert.Contains(overrides, element =>
                (string?)element.Attribute("PartName") == "/docProps/app.xml" &&
                (string?)element.Attribute("ContentType") ==
                "application/vnd.openxmlformats-officedocument.extended-properties+xml");
            Assert.Contains(overrides, element =>
                (string?)element.Attribute("PartName") == "/docProps/custom.xml" &&
                (string?)element.Attribute("ContentType") ==
                "application/vnd.openxmlformats-officedocument.custom-properties+xml");

            var relationships = XDocument.Load(archive.GetEntry("_rels/.rels")!.Open())
                .Root!.Elements(Relationships + "Relationship").ToArray();
            Assert.Equal(1, relationships.Count(element =>
                (string?)element.Attribute("Type") == CoreRelationship &&
                ((string?)element.Attribute("Target") == "docProps/core.xml" ||
                 (string?)element.Attribute("Target") == "/docProps/core.xml")));
            Assert.Equal("existing", relationships.Single(element =>
                (string?)element.Attribute("Id") == "existingCore").Attribute("keep")?.Value);
            Assert.Contains(relationships, element =>
                (string?)element.Attribute("Type") == AppRelationship &&
                (string?)element.Attribute("Target") == "docProps/app.xml");
            Assert.Contains(relationships, element =>
                (string?)element.Attribute("Type") == CustomRelationship &&
                (string?)element.Attribute("Target") == "docProps/custom.xml");
            Assert.Contains(relationships, element => (string?)element.Attribute("Id") == "unrelated");
            Assert.Contains(relationships, element => (string?)element.Attribute("Id") == "otherCustom");
            Assert.Contains(relationships, element => (string?)element.Attribute("Id") == "customRelative");
        }

        DocumentPropertiesPackage.Write(path, new DocumentProperties());

        using var updated = ZipFile.OpenRead(path);
        var finalContentTypes = XDocument.Load(updated.GetEntry("[Content_Types].xml")!.Open());
        var finalOverrides = finalContentTypes.Root!.Elements(ContentTypes + "Override").ToArray();
        Assert.DoesNotContain(finalOverrides, element =>
            (string?)element.Attribute("PartName") == "/docProps/custom.xml");
        Assert.Contains(finalOverrides, element =>
            (string?)element.Attribute("PartName") == "/docProps/core.xml");
        Assert.Contains(finalOverrides, element =>
            (string?)element.Attribute("PartName") == "/docProps/app.xml");
        Assert.Contains(finalOverrides, element =>
            (string?)element.Attribute("PartName") == "/word/document.xml");

        var finalRelationships = XDocument.Load(updated.GetEntry("_rels/.rels")!.Open())
            .Root!.Elements(Relationships + "Relationship").ToArray();
        Assert.DoesNotContain(finalRelationships, element =>
            (string?)element.Attribute("Type") == CustomRelationship &&
            (string?)element.Attribute("Target") == "docProps/custom.xml");
        Assert.Contains(finalRelationships, element => (string?)element.Attribute("Id") == "unrelated");
        Assert.Contains(finalRelationships, element => (string?)element.Attribute("Id") == "customOther");
        Assert.DoesNotContain(finalRelationships, element => (string?)element.Attribute("Id") == "otherCustom");
        Assert.DoesNotContain(finalRelationships, element => (string?)element.Attribute("Id") == "customRelative");
        Assert.Contains(finalRelationships, element =>
            (string?)element.Attribute("Type") == CoreRelationship);
        Assert.Contains(finalRelationships, element =>
            (string?)element.Attribute("Type") == AppRelationship);
    }

    private static void WriteEntry(ZipArchive archive, string name, XDocument xml)
    {
        using var stream = archive.CreateEntry(name).Open();
        xml.Save(stream);
    }

    public void Dispose() => Directory.Delete(root, true);
}
