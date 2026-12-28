namespace NetStar.Core.Explorer;

public sealed record FileSystemEntryProperties(
    string Name,
    string FullPath,
    bool IsDirectory,
    long SizeBytes,
    int FileCount,
    int DirectoryCount,
    DateTime CreatedUtc,
    DateTime ModifiedUtc,
    FileAttributes Attributes);

public static class FileSystemOperations
{
    public static string CreateFile(string parentDirectory, string name)
    {
        var validated = ValidateName(name);
        var fullPath = Path.Combine(parentDirectory, validated);
        if (File.Exists(fullPath) || Directory.Exists(fullPath))
        {
            throw new IOException($"An item named '{validated}' already exists.");
        }

        var dir = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        using (File.Create(fullPath))
        {
        }

        return fullPath;
    }

    public static string CreateDirectory(string parentDirectory, string name)
    {
        var validated = ValidateName(name);
        var fullPath = Path.Combine(parentDirectory, validated);
        if (File.Exists(fullPath) || Directory.Exists(fullPath))
        {
            throw new IOException($"An item named '{validated}' already exists.");
        }

        Directory.CreateDirectory(fullPath);
        return fullPath;
    }

    public static string Rename(string fullPath, string newName)
    {
        var validated = ValidateName(newName);
        var parent = Path.GetDirectoryName(fullPath)
            ?? throw new InvalidOperationException("Cannot rename a root path.");
        var destination = Path.Combine(parent, validated);

        if (string.Equals(Path.GetFullPath(fullPath), Path.GetFullPath(destination), StringComparison.Ordinal))
        {
            return destination;
        }

        var isCaseOnlyChange = string.Equals(
            Path.GetFullPath(fullPath),
            Path.GetFullPath(destination),
            StringComparison.OrdinalIgnoreCase);

        if (!isCaseOnlyChange && (File.Exists(destination) || Directory.Exists(destination)))
        {
            throw new IOException($"An item named '{validated}' already exists.");
        }

        if (Directory.Exists(fullPath))
        {
            if (isCaseOnlyChange)
            {
                var tempPath = Path.Combine(parent, $".netstar_tmp_{Guid.NewGuid():N}");
                Directory.Move(fullPath, tempPath);
                Directory.Move(tempPath, destination);
            }
            else
            {
                Directory.Move(fullPath, destination);
            }
        }
        else if (File.Exists(fullPath))
        {
            File.Move(fullPath, destination);
        }
        else
        {
            throw new FileNotFoundException($"Item not found: '{fullPath}'.", fullPath);
        }

        return destination;
    }

    public static bool TryRemapPath(
        string? candidatePath,
        string oldPath,
        string newPath,
        out string remappedPath)
    {
        remappedPath = string.Empty;
        if (string.IsNullOrWhiteSpace(candidatePath) ||
            string.IsNullOrWhiteSpace(oldPath) ||
            string.IsNullOrWhiteSpace(newPath))
        {
            return false;
        }

        string normalizedCandidate;
        string normalizedOld;
        string normalizedNew;
        try
        {
            normalizedCandidate = Path.GetFullPath(candidatePath);
            normalizedOld = Path.GetFullPath(oldPath)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            normalizedNew = Path.GetFullPath(newPath)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch
        {
            return false;
        }

        if (string.Equals(normalizedCandidate, normalizedOld, StringComparison.OrdinalIgnoreCase))
        {
            remappedPath = normalizedNew;
            return true;
        }

        var oldPrefix = normalizedOld + Path.DirectorySeparatorChar;
        if (normalizedCandidate.StartsWith(oldPrefix, StringComparison.OrdinalIgnoreCase))
        {
            var relative = normalizedCandidate[oldPrefix.Length..];
            remappedPath = Path.Combine(normalizedNew, relative);
            return true;
        }

        return false;
    }

    public static void Delete(string fullPath)
    {
        if (Directory.Exists(fullPath))
        {
            Directory.Delete(fullPath, recursive: true);
        }
        else if (File.Exists(fullPath))
        {
            File.Delete(fullPath);
        }
        else
        {
            throw new FileNotFoundException($"Item not found: '{fullPath}'.", fullPath);
        }
    }

    public static string CopyOrMove(string sourcePath, string targetDirectory, bool move)
    {
        if (!Directory.Exists(targetDirectory))
        {
            throw new DirectoryNotFoundException($"Target directory not found: '{targetDirectory}'.");
        }

        var name = Path.GetFileName(sourcePath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        var destination = Path.Combine(targetDirectory, name);

        if (Directory.Exists(sourcePath))
        {
            var srcFull = Path.GetFullPath(sourcePath).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var dstFull = Path.GetFullPath(destination).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (dstFull.StartsWith(srcFull, StringComparison.OrdinalIgnoreCase))
            {
                throw new IOException("Cannot copy or move a folder into itself.");
            }

            if (move)
            {
                if (Directory.Exists(destination) || File.Exists(destination))
                {
                    throw new IOException($"An item named '{name}' already exists.");
                }

                Directory.Move(sourcePath, destination);
            }
            else
            {
                destination = GetUniquePath(destination, isDirectory: true);
                CopyDirectoryRecursive(sourcePath, destination);
            }
        }
        else if (File.Exists(sourcePath))
        {
            if (move)
            {
                if (File.Exists(destination) || Directory.Exists(destination))
                {
                    throw new IOException($"An item named '{name}' already exists.");
                }

                File.Move(sourcePath, destination);
            }
            else
            {
                destination = GetUniquePath(destination, isDirectory: false);
                File.Copy(sourcePath, destination);
            }
        }
        else
        {
            throw new FileNotFoundException($"Source item not found: '{sourcePath}'.", sourcePath);
        }

        return destination;
    }

    public static FileSystemEntryProperties GetProperties(string fullPath, CancellationToken cancellationToken = default)
    {
        if (Directory.Exists(fullPath))
        {
            var info = new DirectoryInfo(fullPath);
            long size = 0;
            var fileCount = 0;
            var dirCount = 0;

            try
            {
                foreach (var entry in info.EnumerateFileSystemInfos("*", new EnumerationOptions
                         {
                             RecurseSubdirectories = true,
                             IgnoreInaccessible = true
                         }))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (entry is DirectoryInfo)
                    {
                        dirCount++;
                    }
                    else if (entry is FileInfo fi)
                    {
                        fileCount++;
                        size += fi.Length;
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Keep partial stats if directory cannot be fully enumerated.
            }

            return new FileSystemEntryProperties(
                info.Name,
                info.FullName,
                IsDirectory: true,
                SizeBytes: size,
                FileCount: fileCount,
                DirectoryCount: dirCount,
                CreatedUtc: info.CreationTimeUtc,
                ModifiedUtc: info.LastWriteTimeUtc,
                Attributes: info.Attributes);
        }

        if (File.Exists(fullPath))
        {
            var info = new FileInfo(fullPath);
            return new FileSystemEntryProperties(
                info.Name,
                info.FullName,
                IsDirectory: false,
                SizeBytes: info.Length,
                FileCount: 1,
                DirectoryCount: 0,
                CreatedUtc: info.CreationTimeUtc,
                ModifiedUtc: info.LastWriteTimeUtc,
                Attributes: info.Attributes);
        }

        throw new FileNotFoundException($"Item not found: '{fullPath}'.", fullPath);
    }

    public static string FormatSize(long bytes)
    {
        if (bytes < 1024)
        {
            return $"{bytes} B";
        }

        double value = bytes / 1024.0;
        if (value < 1024)
        {
            return $"{value:0.#} KB";
        }

        value /= 1024.0;
        if (value < 1024)
        {
            return $"{value:0.##} MB";
        }

        value /= 1024.0;
        return $"{value:0.##} GB";
    }

    private static void CopyDirectoryRecursive(string sourceDir, string destinationDir)
    {
        Directory.CreateDirectory(destinationDir);
        foreach (var file in Directory.EnumerateFiles(sourceDir))
        {
            var target = Path.Combine(destinationDir, Path.GetFileName(file));
            File.Copy(file, target);
        }

        foreach (var dir in Directory.EnumerateDirectories(sourceDir))
        {
            var target = Path.Combine(destinationDir, Path.GetFileName(dir));
            CopyDirectoryRecursive(dir, target);
        }
    }

    private static string GetUniquePath(string path, bool isDirectory)
    {
        if (!File.Exists(path) && !Directory.Exists(path))
        {
            return path;
        }

        var parent = Path.GetDirectoryName(path) ?? string.Empty;
        var baseName = isDirectory ? Path.GetFileName(path) : Path.GetFileNameWithoutExtension(path);
        var ext = isDirectory ? string.Empty : Path.GetExtension(path);

        for (var i = 1; i < 1000; i++)
        {
            var candidate = Path.Combine(parent, $"{baseName} ({i}){ext}");
            if (!File.Exists(candidate) && !Directory.Exists(candidate))
            {
                return candidate;
            }
        }

        return Path.Combine(parent, $"{baseName}_{Guid.NewGuid():N}{ext}");
    }

    private static string ValidateName(string name)
    {
        var trimmed = name?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
        {
            throw new ArgumentException("Name cannot be empty.", nameof(name));
        }

        if (trimmed is "." or "..")
        {
            throw new ArgumentException($"Invalid name: '{trimmed}'.", nameof(name));
        }

        if (trimmed.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            trimmed.Contains('/') ||
            trimmed.Contains('\\'))
        {
            throw new ArgumentException($"Name contains invalid characters: '{trimmed}'.", nameof(name));
        }

        return trimmed;
    }
}
