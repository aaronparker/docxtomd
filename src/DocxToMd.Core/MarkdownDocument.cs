using System.Text;
using System.Collections.ObjectModel;
using Markdig;
using Markdig.Extensions.AutoIdentifiers;
using Markdig.Renderers;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace DocxToMd.Core;

public sealed record MarkdownDocument(string Path, string Text, string PreviewBody,
    IReadOnlyDictionary<string, PreviewResource> Images)
{
    public IReadOnlyDictionary<string, PreviewResource?> ImageReferences { get; init; } =
        new ReadOnlyDictionary<string, PreviewResource?>(new Dictionary<string, PreviewResource?>());
    public DocumentProperties DocumentProperties { get; init; } = new();
    public IReadOnlyList<string> FrontmatterWarnings { get; init; } = Array.Empty<string>();
}

public static class DocumentLoader
{
    internal static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UsePipeTables()
        .UseTaskLists()
        .UseAutoLinks()
        .UseEmphasisExtras()
        .UseAutoIdentifiers(AutoIdentifierOptions.GitHub)
        .DisableHtml()
        .Build();

    public static async Task<MarkdownDocument> LoadAsync(string path)
    {
        var fullPath = System.IO.Path.GetFullPath(path);
        var bytes = await File.ReadAllBytesAsync(fullPath).ConfigureAwait(false);
        return await Task.Run(() => Render(fullPath, Decode(bytes))).ConfigureAwait(false);
    }

    public static MarkdownDocument Render(string path, string text, IReadOnlySet<string>? allowedImages = null)
    {
        var fullPath = System.IO.Path.GetFullPath(path);
        var frontmatter = Frontmatter.Parse(text);
        var previewText = frontmatter.Body;
        var document = Markdown.Parse(previewText, Pipeline);
        var images = new LocalImages(System.IO.Path.GetDirectoryName(fullPath)!);
        var imageResources = new Dictionary<string, PreviewResource>();
        var imageReferences = new Dictionary<string, PreviewResource?>(StringComparer.Ordinal);
        var imageUrls = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var link in document.Descendants<LinkInline>())
        {
            var url = link.GetDynamicUrl?.Invoke() ?? link.Url ?? "";
            link.GetDynamicUrl = null;
            if (link.IsImage)
            {
                if (!imageUrls.TryGetValue(url, out var imageUrl))
                {
                    var image = allowedImages is null || allowedImages.Contains(url) ? images.Read(url) : null;
                    imageReferences.Add(url, image);
                    imageUrl = image is null ? "data:," : $"images/{imageResources.Count}";
                    if (image is not null) imageResources.Add(imageUrl, image);
                    imageUrls.Add(url, imageUrl);
                }
                link.Url = imageUrl;
            }
            else
            {
                var safeLink = url.StartsWith('#') && !url.Any(char.IsControl) && !url.Any(char.IsWhiteSpace)
                    ? url : SafeLink(url);
                link.Url = safeLink.Length == 0 ? "about:blank#blocked" : safeLink;
            }
        }

        using var writer = new StringWriter();
        var renderer = new HtmlRenderer(writer);
        Pipeline.Setup(renderer);
        renderer.Render(document);
        writer.Flush();
        return new MarkdownDocument(fullPath, text, writer.ToString(), imageResources.AsReadOnly())
        {
            ImageReferences = new ReadOnlyDictionary<string, PreviewResource?>(imageReferences),
            DocumentProperties = frontmatter.Properties,
            FrontmatterWarnings = frontmatter.DuplicateKeys.Select(key =>
                $"Duplicate frontmatter key '{key}' was resolved by retaining the last value.").ToArray()
        };
    }

    public static string SafeLink(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
        (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            ? uri.AbsoluteUri : "";

    private static string Decode(byte[] bytes)
    {
        Encoding encoding;
        var offset = 0;
        if (bytes.AsSpan().StartsWith(new byte[] { 0xff, 0xfe, 0x00, 0x00 }))
            (encoding, offset) = (new UTF32Encoding(false, true, true), 4);
        else if (bytes.AsSpan().StartsWith(new byte[] { 0x00, 0x00, 0xfe, 0xff }))
            (encoding, offset) = (new UTF32Encoding(true, true, true), 4);
        else if (bytes.AsSpan().StartsWith(new byte[] { 0xef, 0xbb, 0xbf }))
            (encoding, offset) = (new UTF8Encoding(false, true), 3);
        else if (bytes.AsSpan().StartsWith(new byte[] { 0xff, 0xfe }))
            (encoding, offset) = (new UnicodeEncoding(false, true, true), 2);
        else if (bytes.AsSpan().StartsWith(new byte[] { 0xfe, 0xff }))
            (encoding, offset) = (new UnicodeEncoding(true, true, true), 2);
        else
            encoding = new UTF8Encoding(false, true);
        var text = encoding.GetString(bytes, offset, bytes.Length - offset);
        if (text.Contains('\0'))
            throw new InvalidDataException("The file contains NUL characters and is not supported Unicode text.");
        return text;
    }
}
