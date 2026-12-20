using NetStar.Sdk;

namespace NetStar.Core.Explorer;

public sealed class FileSystemExplorerProvider : IExplorerProvider, IExplorerChangeNotifier
{
    public const string ProviderId = "netstar.explorer.filesystem";

    private static readonly HashSet<string> IgnoredDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git"
    };

    public string Id => ProviderId;
    public string DisplayName => "Průzkumník souborů";
    public int Priority => 0;

    public bool CanHandle(string rootPath) =>
        !string.IsNullOrWhiteSpace(rootPath) && Directory.Exists(rootPath);

    public IDisposable? Watch(string rootPath, Action<string?> onChanged)
    {
        if (!CanHandle(rootPath))
        {
            return null;
        }

        try
        {
            return new FileSystemExplorerWatcher(rootPath, onChanged, IgnoredDirectories);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    public Task<IReadOnlyList<ExplorerNode>> GetRootsAsync(
        string rootPath,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!Directory.Exists(rootPath))
        {
            return Task.FromResult<IReadOnlyList<ExplorerNode>>([]);
        }

        var fullPath = Path.GetFullPath(rootPath);
        var name = Path.GetFileName(fullPath);
        if (string.IsNullOrWhiteSpace(name))
        {
            name = fullPath;
        }

        var rootNode = new ExplorerNode(
            Id: fullPath,
            Name: name,
            FullPath: fullPath,
            IsDirectory: true,
            IconKey: "folder",
            HasChildren: HasVisibleChildren(fullPath));

        return Task.FromResult<IReadOnlyList<ExplorerNode>>([rootNode]);
    }

    public Task<IReadOnlyList<ExplorerNode>> GetChildrenAsync(
        ExplorerNode node,
        CancellationToken cancellationToken = default)
    {
        return Task.Run<IReadOnlyList<ExplorerNode>>(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!node.IsDirectory || !Directory.Exists(node.FullPath))
            {
                return [];
            }

            var directories = new List<ExplorerNode>();
            var files = new List<ExplorerNode>();

            try
            {
                foreach (var entry in Directory.EnumerateDirectories(node.FullPath))
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    var dirName = Path.GetFileName(entry);
                    if (IgnoredDirectories.Contains(dirName))
                    {
                        continue;
                    }

                    directories.Add(new ExplorerNode(
                        Id: entry,
                        Name: dirName,
                        FullPath: entry,
                        IsDirectory: true,
                        IconKey: "folder",
                        HasChildren: HasVisibleChildren(entry)));
                }

                foreach (var entry in Directory.EnumerateFiles(node.FullPath))
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    var fileName = Path.GetFileName(entry);
                    files.Add(new ExplorerNode(
                        Id: entry,
                        Name: fileName,
                        FullPath: entry,
                        IsDirectory: false,
                        IconKey: ResolveFileIconKey(fileName),
                        HasChildren: false));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return [];
            }

            directories.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));
            files.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));

            directories.AddRange(files);
            return directories;
        }, cancellationToken);
    }

    public static string ResolveFileIconKey(string fileName)
    {
        if (string.Equals(fileName, ".gitignore", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(fileName, ".editorconfig", StringComparison.OrdinalIgnoreCase))
        {
            return "file.config";
        }

        return Path.GetExtension(fileName).ToLowerInvariant() switch
        {
            ".cs" => "file.csharp",
            ".json" => "file.json",
            ".md" or ".markdown" => "file.markdown",
            ".csproj" or ".fsproj" or ".vbproj" or ".props" or ".targets" => "file.project",
            ".sln" or ".slnx" => "file.solution",
            ".xml" or ".yaml" or ".yml" or ".toml" or ".ini" => "file.config",
            _ => "file"
        };
    }

    private static bool HasVisibleChildren(string directoryPath)
    {
        try
        {
            return Directory.EnumerateFileSystemEntries(directoryPath)
                .Any(entry => !IgnoredDirectories.Contains(Path.GetFileName(entry)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
