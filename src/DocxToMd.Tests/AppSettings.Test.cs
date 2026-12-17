namespace DocxToMd;

internal static class AppSettings
{
    private static readonly Dictionary<string, object> values = new();
    internal static string LocalFolderPath { get; set; } = null!;

    internal static object? GetValue(string key) =>
        values.TryGetValue(key, out var value) ? value : null;

    internal static void SetValue(string key, object? value)
    {
        if (value is string text && System.Text.Encoding.Unicode.GetByteCount(text) > 8192)
            throw new ArgumentException("LocalSettings values cannot exceed 8 KiB.");
        if (value is null) values.Remove(key);
        else values[key] = value;
    }
}
