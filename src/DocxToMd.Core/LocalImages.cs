using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace DocxToMd.Core;

public sealed class LocalImages(string documentDirectory)
{
    public PreviewResource? Read(string reference)
    {
        try
        {
            var path = Uri.UnescapeDataString(reference.Split('?', '#')[0]);
            if (string.IsNullOrWhiteSpace(path) || Path.IsPathRooted(path) ||
                path.Contains(':') || path.Contains('\0'))
                return null;

            var mime = Path.GetExtension(path).ToLowerInvariant() switch
            {
                ".png" => "image/png", ".jpg" or ".jpeg" => "image/jpeg",
                ".gif" => "image/gif", ".webp" => "image/webp",
                ".bmp" => "image/bmp", _ => null
            };
            if (mime is null) return null;

            var candidate = Path.GetFullPath(Path.Combine(documentDirectory, path));
            var root = Path.GetFullPath(documentDirectory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!candidate.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return null;

            using var rootHandle = CreateFile(root, 0, 3, IntPtr.Zero, 3, 0x02000000, IntPtr.Zero);
            if (rootHandle.IsInvalid) return null;
            var directories = new List<SafeFileHandle>();
            try
            {
                var parts = Path.GetRelativePath(root, candidate).Split(Path.DirectorySeparatorChar);
                var current = root;
                for (var i = 0; i < parts.Length - 1; i++)
                {
                    current = Path.Combine(current, parts[i]);
                    var directory = CreateFile(current, 0, 3, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero);
                    directories.Add(directory);
                    if (directory.IsInvalid || IsReparsePoint(directory)) return null;
                }

                using var file = CreateFile(candidate, 0x80000000, 3, IntPtr.Zero, 3, 0x00200000, IntPtr.Zero);
                if (file.IsInvalid || IsReparsePoint(file)) return null;
                var resolvedRoot = FinalPath(rootHandle).TrimEnd('\\') + "\\";
                if (!FinalPath(file).StartsWith(resolvedRoot, StringComparison.OrdinalIgnoreCase)) return null;
                using var stream = new FileStream(file, FileAccess.Read);
                using var buffer = new MemoryStream();
                stream.CopyTo(buffer);
                return new PreviewResource(mime, buffer.ToArray());
            }
            finally
            {
                foreach (var directory in directories) directory.Dispose();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    private static bool IsReparsePoint(SafeFileHandle handle)
    {
        if (!GetFileInformationByHandle(handle, out var information))
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        return (information.FileAttributes & 0x400) != 0;
    }

    private static string FinalPath(SafeFileHandle handle)
    {
        var buffer = new StringBuilder(32768);
        var count = GetFinalPathNameByHandle(handle, buffer, (uint)buffer.Capacity, 0);
        if (count == 0 || count >= buffer.Capacity)
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        return buffer.ToString();
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandle(SafeFileHandle file, StringBuilder path, uint length, uint flags);

    [StructLayout(LayoutKind.Sequential)]
    private struct FileInformation
    {
        public uint FileAttributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME CreationTime, LastAccessTime, LastWriteTime;
        public uint VolumeSerialNumber, FileSizeHigh, FileSizeLow, NumberOfLinks, FileIndexHigh, FileIndexLow;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out FileInformation information);
}
