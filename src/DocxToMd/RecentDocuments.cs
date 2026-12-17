using System.Text.Json;
using System.Text.Json.Serialization;
using System.Security.Cryptography;
using System.Text;

namespace DocxToMd;

[JsonSerializable(typeof(List<RecentDocument>))]
internal partial class RecentDocumentsJsonContext : JsonSerializerContext;

internal static class RecentDocuments
{
    private const string Key = "RecentDocuments";
    private const string FileName = "recent-documents.json";

    internal static List<RecentDocument> Read() => WithLock(ReadCore);

    internal static void Record(IEnumerable<string> paths) => WithLock(() =>
    {
        Write(RecentHistory.Record(ReadCore(), paths, DateTimeOffset.UtcNow));
        return true;
    });

    internal static void Remove(string path) => WithLock(() =>
    {
        var entries = ReadCore();
        entries.RemoveAll(entry => string.Equals(entry.Path, path, StringComparison.OrdinalIgnoreCase));
        Write(entries);
        return true;
    });

    internal static void Clear() => WithLock(() =>
    {
        AppSettings.SetValue(Key, null);
        File.Delete(HistoryPath);
        return true;
    });

    private static string HistoryPath => Path.Combine(AppSettings.LocalFolderPath, FileName);

    private static List<RecentDocument> ReadCore()
    {
        try { return Deserialize(File.ReadAllText(HistoryPath)); }
        catch (FileNotFoundException) { }
        if (AppSettings.GetValue(Key) is not string json) return [];
        var entries = Deserialize(json);
        Write(entries);
        AppSettings.SetValue(Key, null);
        return entries;
    }

    private static List<RecentDocument> Deserialize(string json) =>
        JsonSerializer.Deserialize(json, RecentDocumentsJsonContext.Default.ListRecentDocument)
        ?? throw new InvalidDataException("Recent document history is invalid.");

    private static void Write(List<RecentDocument> entries)
    {
        var path = HistoryPath;
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(entries, RecentDocumentsJsonContext.Default.ListRecentDocument));
            File.Move(temporary, path, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }

    private static T WithLock<T>(Func<T> action)
    {
        var identity = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            Path.GetFullPath(AppSettings.LocalFolderPath).ToUpperInvariant())));
        using var gate = new Mutex(false, @"Local\DocxToMd.RecentDocuments." + identity);
        var acquired = false;
        try
        {
            try { acquired = gate.WaitOne(TimeSpan.FromSeconds(15)); }
            catch (AbandonedMutexException) { acquired = true; }
            if (!acquired) throw new TimeoutException("Timed out accessing recent document history.");
            return action();
        }
        finally
        {
            if (acquired) gate.ReleaseMutex();
        }
    }
}
