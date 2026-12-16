using System.Text;
using DocxToMd.Core;

namespace DocxToMd.Tests;

public sealed class DocumentTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "docxtomd-test-" + Guid.NewGuid());

    public DocumentTests() => Directory.CreateDirectory(root);

    [Fact]
    public async Task LoadsUnicodeAndGfmWithoutChangingFile()
    {
        var path = Path.Combine(root, "example.markdown");
        var text = "# Héllo\n\n| A | B |\n|---|---|\n| 1 | 2 |\n\n- [x] Done";
        var bytes = Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(text)).ToArray();
        await File.WriteAllBytesAsync(path, bytes);
        var result = await DocumentLoader.LoadAsync(path);
        Assert.Equal(text, result.Text);
        Assert.Contains("<table>", result.PreviewBody);
        Assert.Contains("checkbox", result.PreviewBody);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(path));
    }

    [Fact]
    public async Task RejectsMissingAndInvalidText()
    {
        await Assert.ThrowsAsync<FileNotFoundException>(() => DocumentLoader.LoadAsync(Path.Combine(root, "missing.md")));
        var path = Path.Combine(root, "bad.md");
        await File.WriteAllBytesAsync(path, [0xff, 0xff]);
        await Assert.ThrowsAsync<DecoderFallbackException>(() => DocumentLoader.LoadAsync(path));
    }

    [Fact]
    public async Task PreviewBlocksRawHtmlAndUnsafeLinksAndImages()
    {
        var path = Path.Combine(root, "doc.md");
        await File.WriteAllTextAsync(path, """
            <script>alert(1)</script>
            [bad](file:///C:/secret)
            [good](https://example.com/)
            ![remote](https://example.com/image.png)
            ![escape](../secret.png)
            """);
        var body = (await DocumentLoader.LoadAsync(path)).PreviewBody;
        Assert.DoesNotContain("<script>", body);
        Assert.DoesNotContain("file:///", body);
        Assert.Contains("about:blank#blocked", body);
        Assert.DoesNotContain("https://example.com/image.png", body);
        Assert.Contains("https://example.com/", body);
        Assert.Contains("data:,", body);
    }

    [Fact]
    public void PreviewSupportsHeadingFragmentLinks()
    {
        var body = DocumentLoader.Render(Path.Combine(root, "doc.md"),
            "[Go](#heading)\n\n# Heading\n\n# Heading").PreviewBody;
        Assert.Contains("href=\"#heading\"", body);
        Assert.Contains("id=\"heading\"", body);
        Assert.Contains("id=\"heading-1\"", body);
    }

    [Fact]
    public async Task ImagesAreConfinedToDocumentTreeIncludingDirectoryLinks()
    {
        var inside = Path.Combine(root, "inside");
        var outside = Path.Combine(root, "outside");
        Directory.CreateDirectory(inside);
        Directory.CreateDirectory(outside);
        await File.WriteAllBytesAsync(Path.Combine(inside, "ok.png"), [1, 2, 3]);
        await File.WriteAllBytesAsync(Path.Combine(outside, "secret.png"), [4, 5, 6]);
        var images = new LocalImages(inside);
        Assert.Equal("image/png", images.Read("ok.png")?.ContentType);
        Assert.Null(images.Read("../outside/secret.png"));
        Assert.Null(images.Read(Path.Combine(outside, "secret.png")));
        Assert.Null(images.Read("https://example.com/a.png"));
        Assert.Null(images.Read("%2e%2e/outside/secret.png"));
        Assert.Null(images.Read("data:image/png;base64,AQID"));
        var link = Path.Combine(inside, "linked");
        Directory.CreateSymbolicLink(link, outside);
        Assert.Null(images.Read("linked/secret.png"));
        var fileLink = Path.Combine(inside, "file-link.png");
        File.CreateSymbolicLink(fileLink, Path.Combine(outside, "secret.png"));
        Assert.Null(images.Read("file-link.png"));
    }

    [Fact]
    public async Task LargeImagesAreSeparateSnapshotsRefreshedOnlyOnReload()
    {
        var path = Path.Combine(root, "large.md");
        var imagePath = Path.Combine(root, "large.png");
        var image = new byte[3 * 1024 * 1024 + 1];
        Random.Shared.NextBytes(image);
        await File.WriteAllBytesAsync(imagePath, image);
        var text = "![first](large.png)\n\n![again](large.png)\n\n![missing](missing.png)";
        await File.WriteAllTextAsync(path, text);

        var document = await DocumentLoader.LoadAsync(path);
        var resource = Assert.Single(document.Images).Value;
        Assert.Contains("src=\"images/0\"", document.PreviewBody);
        Assert.Contains("data:,", document.PreviewBody);
        Assert.DoesNotContain("base64", document.PreviewBody);
        Assert.True(Encoding.UTF8.GetByteCount(document.PreviewBody) < 1024);
        Assert.Equal(text, await File.ReadAllTextAsync(path));
        Assert.Equal(image, await File.ReadAllBytesAsync(imagePath));

        await File.WriteAllBytesAsync(imagePath, [1, 2, 3]);
        using var snapshot = resource.OpenRead();
        using var buffer = new MemoryStream();
        await snapshot.CopyToAsync(buffer);
        Assert.Equal(image, buffer.ToArray());
        var reloaded = await DocumentLoader.LoadAsync(path);
        using var updated = Assert.Single(reloaded.Images).Value.OpenRead();
        Assert.Equal(3, updated.Length);
        Assert.Equal(image.Length, snapshot.Length);
    }

    [Fact]
    public async Task PreviewResponsesSupportLargeHtmlAndIsolateDocumentResources()
    {
        var html = "<p>" + new string('x', 2 * 1024 * 1024 + 1) + "</p>";
        var images = new Dictionary<string, PreviewResource>
        {
            ["images/0"] = new("image/png", [1, 2, 3])
        };
        var first = new PreviewContent(html, images);
        var next = new PreviewContent("<p>Next</p>", images);
        using var document = first.FindResource(first.DocumentUri.AbsoluteUri)!.OpenRead();
        using var reader = new StreamReader(document);
        Assert.Equal(html, await reader.ReadToEndAsync());
        var imageUri = new Uri(first.DocumentUri, "images/0").AbsoluteUri;
        using var image = first.FindResource(imageUri)!.OpenRead();
        using var repeated = first.FindResource(imageUri)!.OpenRead();
        Assert.Equal(1, image.ReadByte());
        Assert.Equal(1, repeated.ReadByte());
        Assert.False(image.CanWrite);
        Assert.Null(next.FindResource(imageUri));
        Assert.Null(next.FindResource(first.DocumentUri.AbsoluteUri));
        Assert.Null(first.FindResource(imageUri + "?other"));
        Assert.Null(first.FindResource(new Uri(first.DocumentUri, "images/1").AbsoluteUri));
        Assert.Null(first.FindResource("https://example.com/image.png"));
        Assert.Null(first.FindResource("file:///C:/secret.png"));
    }

    public void Dispose() => Directory.Delete(root, true);
}
