using DocxToMd.Core;

namespace DocxToMd.Tests;

public sealed class IncomingDocumentTests
{
    [Theory]
    [InlineData(@"C:\Documents\source.docx", IncomingDocumentKind.Word)]
    [InlineData(@"C:\Documents\notes.MD", IncomingDocumentKind.Markdown)]
    [InlineData(@"C:\Documents\notes.markdown", IncomingDocumentKind.Markdown)]
    public void CreatesRequestsForSupportedFileTypes(string path, IncomingDocumentKind expectedKind)
    {
        Assert.True(IncomingDocument.TryCreate([path], out var document, out var error), error);
        Assert.Equal(new IncomingDocument(path, expectedKind), document);
        Assert.Empty(error);
    }

    [Fact]
    public void RejectsMixedAndMultipleFileSetsWithoutSelectingOne()
    {
        Assert.False(IncomingDocument.TryCreate(
            [@"C:\Documents\source.docx", @"C:\Documents\notes.md"], out var document, out var error));
        Assert.Null(document);
        Assert.Contains("exactly one", error);
        Assert.Contains("No files were opened", error);
    }

    [Theory]
    [InlineData(".txt")]
    [InlineData("")]
    public void RejectsUnsupportedOrPathlessItems(string path)
    {
        var itemPath = path.Length == 0 ? null : $@"C:\Documents\notes{path}";
        Assert.False(IncomingDocument.TryCreate([itemPath], out var document, out var error));
        Assert.Null(document);
        Assert.Contains("No files were opened", error);
    }
}
