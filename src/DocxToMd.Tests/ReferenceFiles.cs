namespace DocxToMd.Tests;

internal static class ReferenceFiles
{
    public static string GetPath(string fileName) =>
        Path.Combine(AppContext.BaseDirectory, "reference", fileName);
}
