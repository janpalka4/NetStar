namespace NetStar.Core.Editor;

public enum FileViewerKind
{
    Text,
    Image,
    Binary
}

/// <summary>
/// Classifies a file into Text, Image, or Binary so the IDE can route images to the image viewer
/// and binary files (e.g. .dll, .exe, .pdb) to the hex editor instead of the text editor.
/// </summary>
public static class FileViewerClassifier
{
    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".ico", ".tif", ".tiff"
    };

    private static readonly HashSet<string> BinaryExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".dll", ".exe", ".pdb", ".so", ".dylib", ".bin", ".dat", ".obj", ".lib", ".a",
        ".class", ".pyc", ".zip", ".nupkg", ".nspkg", ".7z", ".tar", ".gz", ".wasm",
        ".sqlite", ".db", ".pdf", ".ttf", ".otf", ".woff", ".woff2"
    };

    public static FileViewerKind Classify(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return FileViewerKind.Text;
        }

        var ext = Path.GetExtension(filePath);
        if (ImageExtensions.Contains(ext))
        {
            return FileViewerKind.Image;
        }

        if (BinaryExtensions.Contains(ext))
        {
            return FileViewerKind.Binary;
        }

        if (File.Exists(filePath) && ContainsNullByte(filePath))
        {
            return FileViewerKind.Binary;
        }

        return FileViewerKind.Text;
    }

    public static bool ContainsNullByte(string filePath, int sampleSize = 8192)
    {
        try
        {
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var buffer = new byte[Math.Min(sampleSize, (int)Math.Min(sampleSize, fs.Length))];
            var read = fs.Read(buffer, 0, buffer.Length);
            return Array.IndexOf(buffer, (byte)0, 0, read) >= 0;
        }
        catch
        {
            return false;
        }
    }

    public static string FormatFileSize(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:F1} KB";
        if (bytes < 1024L * 1024 * 1024) return $"{bytes / (1024.0 * 1024.0):F2} MB";
        return $"{bytes / (1024.0 * 1024.0 * 1024.0):F2} GB";
    }
}
