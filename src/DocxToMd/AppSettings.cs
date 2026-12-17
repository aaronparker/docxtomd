using System.ComponentModel;
using System.Runtime.InteropServices;
using Windows.Foundation.Collections;

namespace DocxToMd;

internal static class AppSettings
{
    private const int ErrorInsufficientBuffer = 122;
    private const int AppModelErrorNoPackage = 15700;

    internal static bool HasPackageIdentity { get; private set; }
    internal static IPropertySet Values { get; } = CreateValues();
    internal static string LocalFolderPath => HasPackageIdentity
        ? Windows.Storage.ApplicationData.Current.LocalFolder.Path
        : Microsoft.Windows.Storage.ApplicationData.GetForUnpackaged("DocxToMd", "DocxToMd").LocalFolder.Path;

    internal static object? GetValue(string key) =>
        Values.TryGetValue(key, out var value) ? value : null;

    internal static event Action<string, object?>? ValueChanged;

    internal static void SetValue(string key, object? value)
    {
        if (value is null)
            Values.Remove(key);
        else
            Values[key] = value;
        ValueChanged?.Invoke(key, value);
    }

    private static IPropertySet CreateValues()
    {
        uint length = 0;
        var result = GetCurrentPackageFullName(ref length, nint.Zero);
        HasPackageIdentity = result == ErrorInsufficientBuffer;
        return result switch
        {
            ErrorInsufficientBuffer => Windows.Storage.ApplicationData.Current.LocalSettings.Values,
            AppModelErrorNoPackage => Microsoft.Windows.Storage.ApplicationData
                .GetForUnpackaged("DocxToMd", "DocxToMd").LocalSettings.Values,
            _ => throw new Win32Exception(result, "Could not determine application package identity.")
        };
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetCurrentPackageFullName(ref uint packageFullNameLength, nint packageFullName);
}
