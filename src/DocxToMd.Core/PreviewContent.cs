using System.Text;

namespace DocxToMd.Core;

public sealed class PreviewResource(string contentType, byte[] content)
{
    public string ContentType { get; } = contentType;

    public Stream OpenRead() => new MemoryStream(content, writable: false);
}

public sealed class PreviewContent
{
    public const string Host = "preview.docxtomd.invalid";

    private readonly Dictionary<string, PreviewResource> resources = new(StringComparer.Ordinal);

    public Uri DocumentUri { get; } = new($"https://{Host}/{Guid.NewGuid():N}/index.html");

    public PreviewContent(string html, IReadOnlyDictionary<string, PreviewResource>? images)
    {
        resources.Add(DocumentUri.AbsoluteUri, new PreviewResource("text/html; charset=utf-8", Encoding.UTF8.GetBytes(html)));
        if (images is null) return;
        foreach (var image in images)
            resources.Add(new Uri(DocumentUri, image.Key).AbsoluteUri, image.Value);
    }

    public PreviewResource? FindResource(string uri) => resources.GetValueOrDefault(uri);
}
