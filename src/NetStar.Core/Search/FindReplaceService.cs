using System.Text.RegularExpressions;

namespace NetStar.Core.Search;

public enum FindScope
{
    CurrentFile,
    CurrentProject,
    Solution
}

public sealed record FindOptions(
    string Pattern,
    bool MatchCase,
    bool WholeWord,
    bool UseRegex,
    FindScope Scope);

public sealed record FindMatch(
    string FilePath,
    string RelativePath,
    int Line,
    int Column,
    int Offset,
    int Length,
    string LinePreview);

public sealed record PendingFileReplacement(
    string FilePath,
    string UpdatedText,
    int ReplacementCount);

public sealed record ReplaceSummary(
    int FilesModified,
    int TotalReplacements,
    IReadOnlyList<PendingFileReplacement> PendingReplacements);

/// <summary>
/// Workspace-aware Find and Replace engine supporting Current File, Current Project, and Solution scopes,
/// with toggleable Regex, Match Whole Word, and Match Case options.
/// </summary>
public sealed class FindReplaceService
{
    private const long MaxFileSizeBytes = 2 * 1024 * 1024;
    private const int MaxMatches = 1000;

    private static readonly HashSet<string> IgnoredDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".vs", ".vscode", ".idea", "bin", "obj", "publish", "node_modules", "packages", "cache", "TestResults"
    };

    private static readonly HashSet<string> BinaryExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".dll", ".exe", ".pdb", ".so", ".dylib", ".a", ".lib", ".o", ".obj",
        ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".ico", ".webp",
        ".zip", ".tar", ".gz", ".7z", ".nupkg", ".nspkg",
        ".pdf", ".woff", ".woff2", ".ttf", ".otf",
        ".sqlite", ".db", ".mdf", ".ldf"
    };

    private static readonly string[] ProjectExtensions = [".csproj", ".fsproj", ".vbproj"];

    public static bool TryBuildRegex(FindOptions options, out Regex? regex, out string? error)
    {
        regex = null;
        error = null;
        if (string.IsNullOrEmpty(options.Pattern))
        {
            return false;
        }

        var body = options.UseRegex ? options.Pattern : Regex.Escape(options.Pattern);
        var pattern = options.WholeWord ? $@"\b(?:{body})\b" : body;
        var regexOptions = RegexOptions.Compiled | RegexOptions.Multiline;
        if (!options.MatchCase)
        {
            regexOptions |= RegexOptions.IgnoreCase;
        }

        try
        {
            regex = new Regex(pattern, regexOptions, TimeSpan.FromSeconds(2));
            return true;
        }
        catch (ArgumentException ex)
        {
            error = $"Invalid regex: {ex.Message}";
            return false;
        }
    }

    public static string? ResolveProjectRoot(string? activeFilePath, string? workspaceRoot)
    {
        if (string.IsNullOrWhiteSpace(activeFilePath))
        {
            return workspaceRoot;
        }

        var dir = Path.GetDirectoryName(activeFilePath);
        while (!string.IsNullOrEmpty(dir))
        {
            try
            {
                if (ProjectExtensions.Any(ext => Directory.EnumerateFiles(dir, $"*{ext}").Any()))
                {
                    return dir;
                }
            }
            catch
            {
                break;
            }

            if (!string.IsNullOrEmpty(workspaceRoot) &&
                string.Equals(Path.GetFullPath(dir), Path.GetFullPath(workspaceRoot), StringComparison.OrdinalIgnoreCase))
            {
                break;
            }

            var parent = Path.GetDirectoryName(dir);
            if (parent == dir)
            {
                break;
            }

            dir = parent;
        }

        return workspaceRoot ?? Path.GetDirectoryName(activeFilePath);
    }

    public IReadOnlyList<FindMatch> FindInText(string text, string filePath, string relativePath, Regex regex)
    {
        var results = new List<FindMatch>();
        if (string.IsNullOrEmpty(text))
        {
            return results;
        }

        var lineStarts = BuildLineStarts(text);
        try
        {
            foreach (Match m in regex.Matches(text))
            {
                if (!m.Success)
                {
                    continue;
                }

                var (line, col, preview) = ResolveLineInfo(text, lineStarts, m.Index);
                results.Add(new FindMatch(filePath, relativePath, line, col, m.Index, m.Length, preview));
                if (results.Count >= MaxMatches)
                {
                    break;
                }
            }
        }
        catch (RegexMatchTimeoutException)
        {
            // Protect UI from catastrophic backtracking.
        }

        return results;
    }

    public (string UpdatedText, int Count) ReplaceInText(string text, Regex regex, string replacement, bool useRegex)
    {
        if (string.IsNullOrEmpty(text))
        {
            return (text, 0);
        }

        var count = 0;
        var updated = regex.Replace(text, match =>
        {
            count++;
            return useRegex ? match.Result(replacement) : replacement;
        });
        return (updated, count);
    }

    public async Task<(IReadOnlyList<FindMatch> Matches, string? Error)> FindAsync(
        FindOptions options,
        string? workspaceRoot,
        string? activeFilePath,
        string? activeFileText,
        CancellationToken cancellationToken = default)
    {
        if (!TryBuildRegex(options, out var regex, out var error) || regex is null)
        {
            return ([], error);
        }

        if (options.Scope == FindScope.CurrentFile)
        {
            if (string.IsNullOrEmpty(activeFileText))
            {
                return ([], null);
            }

            var path = activeFilePath ?? string.Empty;
            var rel = !string.IsNullOrEmpty(workspaceRoot) && !string.IsNullOrEmpty(path)
                ? Path.GetRelativePath(workspaceRoot, path)
                : Path.GetFileName(path);
            return (FindInText(activeFileText, path, rel, regex), null);
        }

        var scopeRoot = options.Scope == FindScope.CurrentProject
            ? ResolveProjectRoot(activeFilePath, workspaceRoot)
            : workspaceRoot;

        if (string.IsNullOrWhiteSpace(scopeRoot) || !Directory.Exists(scopeRoot))
        {
            return ([], null);
        }

        var normalizedActive = !string.IsNullOrEmpty(activeFilePath) ? Path.GetFullPath(activeFilePath) : null;
        var displayRoot = workspaceRoot ?? scopeRoot;

        var matches = await Task.Run(() =>
        {
            var list = new List<FindMatch>();
            foreach (var file in EnumerateFiles(scopeRoot, cancellationToken))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (list.Count >= MaxMatches)
                {
                    break;
                }

                string text;
                var full = Path.GetFullPath(file);
                if (normalizedActive is not null && string.Equals(full, normalizedActive, StringComparison.OrdinalIgnoreCase) && activeFileText is not null)
                {
                    text = activeFileText;
                }
                else
                {
                    try
                    {
                        text = File.ReadAllText(file);
                    }
                    catch
                    {
                        continue;
                    }
                }

                var rel = Path.GetRelativePath(displayRoot, file);
                foreach (var hit in FindInText(text, file, rel, regex))
                {
                    list.Add(hit);
                    if (list.Count >= MaxMatches)
                    {
                        break;
                    }
                }
            }

            return list;
        }, cancellationToken).ConfigureAwait(false);

        return (matches, null);
    }

    public async Task<(ReplaceSummary Summary, string? Error)> ReplaceAllAsync(
        FindOptions options,
        string replacement,
        string? workspaceRoot,
        string? activeFilePath,
        string? activeFileText,
        IReadOnlyDictionary<string, string>? openDocumentTexts = null,
        CancellationToken cancellationToken = default)
    {
        if (!TryBuildRegex(options, out var regex, out var error) || regex is null)
        {
            return (new ReplaceSummary(0, 0, []), error);
        }

        if (options.Scope == FindScope.CurrentFile)
        {
            if (activeFileText is null)
            {
                return (new ReplaceSummary(0, 0, []), null);
            }

            var (updated, count) = ReplaceInText(activeFileText, regex, replacement, options.UseRegex);
            var pending = count > 0
                ? new[] { new PendingFileReplacement(activeFilePath ?? string.Empty, updated, count) }
                : [];
            return (new ReplaceSummary(pending.Length, count, pending), null);
        }

        var scopeRoot = options.Scope == FindScope.CurrentProject
            ? ResolveProjectRoot(activeFilePath, workspaceRoot)
            : workspaceRoot;

        if (string.IsNullOrWhiteSpace(scopeRoot) || !Directory.Exists(scopeRoot))
        {
            return (new ReplaceSummary(0, 0, []), null);
        }

        var normalizedActive = !string.IsNullOrEmpty(activeFilePath) ? Path.GetFullPath(activeFilePath) : null;
        var openMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (openDocumentTexts is not null)
        {
            foreach (var (k, v) in openDocumentTexts)
            {
                if (!string.IsNullOrEmpty(k))
                {
                    openMap[Path.GetFullPath(k)] = v;
                }
            }
        }

        if (normalizedActive is not null && activeFileText is not null)
        {
            openMap[normalizedActive] = activeFileText;
        }

        var summary = await Task.Run(() =>
        {
            var pending = new List<PendingFileReplacement>();
            var total = 0;

            foreach (var file in EnumerateFiles(scopeRoot, cancellationToken))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var full = Path.GetFullPath(file);
                string text;
                if (openMap.TryGetValue(full, out var inMemory))
                {
                    text = inMemory;
                }
                else
                {
                    try
                    {
                        text = File.ReadAllText(file);
                    }
                    catch
                    {
                        continue;
                    }
                }

                var (newText, fileCount) = ReplaceInText(text, regex, replacement, options.UseRegex);
                if (fileCount <= 0)
                {
                    continue;
                }

                // Never auto-save to disk: return pending in-memory edits so the user can review/undo/save.
                pending.Add(new PendingFileReplacement(file, newText, fileCount));
                total += fileCount;
            }

            return new ReplaceSummary(pending.Count, total, pending);
        }, cancellationToken).ConfigureAwait(false);

        return (summary, null);
    }

    private static IEnumerable<string> EnumerateFiles(string root, CancellationToken cancellationToken)
    {
        var stack = new Stack<string>();
        stack.Push(root);

        while (stack.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var dir = stack.Pop();

            IEnumerable<string> subDirs;
            try
            {
                subDirs = Directory.EnumerateDirectories(dir);
            }
            catch
            {
                continue;
            }

            foreach (var sub in subDirs)
            {
                if (!IgnoredDirectories.Contains(Path.GetFileName(sub)))
                {
                    stack.Push(sub);
                }
            }

            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(dir);
            }
            catch
            {
                continue;
            }

            foreach (var file in files)
            {
                if (BinaryExtensions.Contains(Path.GetExtension(file)))
                {
                    continue;
                }

                long size;
                try
                {
                    size = new FileInfo(file).Length;
                }
                catch
                {
                    continue;
                }

                if (size <= MaxFileSizeBytes)
                {
                    yield return file;
                }
            }
        }
    }

    private static List<int> BuildLineStarts(string text)
    {
        var starts = new List<int> { 0 };
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n')
            {
                starts.Add(i + 1);
            }
        }

        return starts;
    }

    private static (int Line, int Column, string Preview) ResolveLineInfo(string text, List<int> lineStarts, int offset)
    {
        var idx = lineStarts.BinarySearch(offset);
        if (idx < 0)
        {
            idx = ~idx - 1;
        }

        var lineStart = lineStarts[idx];
        var lineEnd = idx + 1 < lineStarts.Count ? lineStarts[idx + 1] - 1 : text.Length;
        if (lineEnd > lineStart && text[lineEnd - 1] == '\r')
        {
            lineEnd--;
        }

        var preview = text[lineStart..lineEnd].Trim();
        if (preview.Length > 140)
        {
            preview = preview[..139] + "…";
        }

        return (idx + 1, offset - lineStart + 1, preview);
    }
}
