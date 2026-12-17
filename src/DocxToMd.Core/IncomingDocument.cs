using System.Diagnostics.CodeAnalysis;

namespace DocxToMd.Core;

public enum IncomingDocumentKind
{
    Word,
    Markdown
}

public sealed record IncomingDocument(string Path, IncomingDocumentKind Kind)
{
    public static bool TryCreate(
        IReadOnlyList<string?> paths,
        [NotNullWhen(true)]
        out IncomingDocument? document,
        out string error)
    {
        document = null;
        if (paths.Count != 1)
        {
            error = "Open or drop exactly one file at a time. No files were opened.";
            return false;
        }

        var path = paths[0];
        if (string.IsNullOrWhiteSpace(path))
        {
            error = "The selected item does not have a local file path. No files were opened.";
            return false;
        }

        var kind = System.IO.Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".docx" => IncomingDocumentKind.Word,
            ".md" or ".markdown" => IncomingDocumentKind.Markdown,
            _ => (IncomingDocumentKind?)null
        };
        if (kind is null)
        {
            error = "Supported file types are .docx, .md, and .markdown. No files were opened.";
            return false;
        }

        document = new(path, kind.Value);
        error = "";
        return true;
    }
}
