using System.Text;
using System.IO.Compression;
using DocxToMd.Core;

namespace DocxToMd.Tests;

public sealed class FrontmatterTests
{
    [Fact]
    public void ParseRecognizesFrontmatterAndExcludesItFromBody()
    {
        var text = "---\r\n" +
                   "title: Project overview\r\n" +
                   "custom_properties:\r\n" +
                   "  Approved:\r\n" +
                   "    type: boolean\r\n" +
                   "    value: true\r\n" +
                   "---\r\n" +
                   "# Heading";

        var result = Frontmatter.Parse(text);

        Assert.True(result.HasFrontmatter);
        Assert.Equal("# Heading", result.Body);
        Assert.Equal("Project overview", result.Properties.BuiltIn["title"]);
        Assert.True(Assert.IsType<bool>(result.Properties.Custom["Approved"].Value));
    }

    [Fact]
    public void LeadingHorizontalRuleIsNotFrontmatter()
    {
        var text = "---\n\n# Heading";
        var result = Frontmatter.Parse(text);

        Assert.False(result.HasFrontmatter);
        Assert.Equal(text, result.Body);
    }

    [Fact]
    public void DuplicateKeysRetainLastValue()
    {
        var text = "---\ntitle: First\ntitle: Last\n---\nBody";
        var result = Frontmatter.Parse(text);

        Assert.Equal("Last", result.Properties.BuiltIn["title"]);
        Assert.Contains("title", result.DuplicateKeys);
    }

    [Fact]
    public void MergePreservesBodyAndOmitEmptyProperties()
    {
        var text = "# Heading";
        var result = Frontmatter.Merge(text, new DocumentProperties());

        Assert.Equal(text, result);
    }

    [Fact]
    public void MergeDoesNotEmitYamlDocumentEndMarker()
    {
        var properties = new DocumentProperties();
        properties.BuiltIn["title"] = "Lorem Ipsum";
        properties.Custom["Client"] = new TypedCustomProperty("text", "EUC Pilots");

        var result = Frontmatter.Merge("# Heading", properties);

        Assert.Contains("title: Lorem Ipsum", result);
        Assert.DoesNotContain("\n...\n", result);
        Assert.DoesNotContain("\n...\n---", result);
    }

    [Theory]
    [InlineData("i1", "-128")]
    [InlineData("i2", "-32768")]
    [InlineData("i4", "2147483647")]
    [InlineData("i8", "9223372036854775807")]
    [InlineData("r4", "1.25")]
    [InlineData("r8", "1.23456789012345")]
    public void NumericCustomKindsPreserveTypeAndValue(string type, string value)
    {
        var yaml = $"---\ncustom_properties:\n  Value:\n    type: {type}\n    value: {value}\n---\nBody";
        var result = Frontmatter.Parse(yaml);
        Assert.Equal(type, result.Properties.Custom["Value"].Type);
    }

    [Fact]
    public void UnsupportedCustomTypeFailsActionably()
    {
        var yaml = "---\ncustom_properties:\n  Blob:\n    type: vector\n    value: x\n---\nBody";
        var error = Assert.Throws<InvalidDataException>(() => Frontmatter.Parse(yaml));
        Assert.Contains("Blob", error.Message);
        Assert.Contains("unsupported", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void PreviewUsesOnlyFrontmatterBody()
    {
        var path = Path.Combine(Path.GetTempPath(), "frontmatter-preview.md");
        var text = "---\ntitle: Metadata only\n---\n# Visible heading";
        var document = DocumentLoader.Render(path, text);

        Assert.Contains("<h1", document.PreviewBody);
        Assert.DoesNotContain("Metadata only", document.PreviewBody);
        Assert.Equal("Metadata only", document.DocumentProperties.BuiltIn["title"]);
    }

    [Fact]
    public void WordPackageRoundTripsBuiltInAndTypedCustomProperties()
    {
        var path = Path.Combine(Path.GetTempPath(), "frontmatter-package-" + Guid.NewGuid() + ".docx");
        using (var archive = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            archive.CreateEntry("word/document.xml");
        }
        var properties = new DocumentProperties();
        properties.BuiltIn["title"] = "Project";
        properties.BuiltIn["author"] = "Author";
        properties.Custom["ReviewCount"] = new TypedCustomProperty("i4", 17);
        properties.Custom["Approved"] = new TypedCustomProperty("boolean", true);
        properties.Custom["Score"] = new TypedCustomProperty("r8", 1.23456789012345);

        DocumentPropertiesPackage.Write(path, properties);
        var read = DocumentPropertiesPackage.Read(path);

        Assert.Equal("Project", read.BuiltIn["title"]);
        Assert.Equal("Author", read.BuiltIn["author"]);
        Assert.Equal(17, read.Custom["ReviewCount"].Value);
        Assert.Equal(true, read.Custom["Approved"].Value);
        Assert.Equal(1.23456789012345, read.Custom["Score"].Value);
        File.Delete(path);
    }
}
