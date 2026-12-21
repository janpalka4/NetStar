using System.Text.RegularExpressions;

namespace NetStar.Core.Search;

public enum WorkspaceSearchScope
{
    All,
    Files,
    Symbols,
    Text
}

public enum WorkspaceSearchResultKind
{
    File,
    Type,
    Interface,
    Enum,
    Member,
    Text
}

public sealed record WorkspaceSearchResult(
    WorkspaceSearchResultKind Kind,
    string Title,
    string RelativePath,
    string FilePath,
    int Line,
    int Column,
    string? Preview,
    int Score);

/// <summary>
/// Fast, asynchronous workspace-wide search engine for Rider-style Search Everywhere (Ctrl+T).
/// Supports CamelHumps/fuzzy file matching, lightweight declaration symbol search, and full-text search
/// while skipping build artifacts and binary files.
/// </summary>
public sealed partial class WorkspaceSearchService
{
    private const long MaxTextFileSizeBytes = 2 * 1024 * 1024;
    private const int MaxResultsPerScope = 60;
    private const int MaxTotalResults = 120;

    private static readonly HashSet<string> IgnoredDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git",
        ".vs",
        ".vscode",
        ".idea",
        "bin",
        "obj",
        "publish",
        "node_modules",
        "packages",
        "cache",
        "TestResults"
    };

    private static readonly HashSet<string> BinaryExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".dll", ".exe", ".pdb", ".so", ".dylib", ".a", ".lib", ".o", ".obj",
        ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".ico", ".webp",
        ".zip", ".tar", ".gz", ".7z", ".nupkg", ".nspkg",
        ".pdf", ".woff", ".woff2", ".ttf", ".otf",
        ".sqlite", ".db", ".mdf", ".ldf"
    };

    private static readonly HashSet<string> SymbolExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".cs", ".csx", ".ts", ".tsx", ".js", ".jsx", ".sql", ".py"
    };

    [GeneratedRegex(
        @"^\s*(?:public|private|protected|internal|static|sealed|abstract|partial|readonly|async|virtual|override|extern|new|\s)*\b(?<kind>class|interface|struct|record|enum)\s+(?<name>[A-Za-z_][A-Za-z0-9_]*)",
        RegexOptions.Compiled)]
    private static partial Regex TypeDeclRegex();

    [GeneratedRegex(
        @"^\s*(?:public|private|protected|internal|static|sealed|abstract|virtual|override|async|new|partial)\s+(?:[\w<>\[\],\.\?\(\)\s]+?\s+)?(?<name>[A-Za-z_][A-Za-z0-9_]*)\s*(?:<[^>]+>)?\s*\(",
        RegexOptions.Compiled)]
    private static partial Regex MethodDeclRegex();

    [GeneratedRegex(
        @"^\s*(?:CREATE|ALTER)\s+(?:OR\s+REPLACE\s+)?(?<kind>TABLE|VIEW|PROCEDURE|PROC|FUNCTION|INDEX)\s+(?:IF\s+NOT\s+EXISTS\s+)?(?<name>[\[\]""`\w\.]+)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase)]
    private static partial Regex SqlDeclRegex();

    private static readonly HashSet<string> ExcludedMethodNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "if", "for", "foreach", "while", "switch", "catch", "using", "lock", "return", "throw", "new", "typeof", "nameof", "sizeof"
    };

    public async Task<IReadOnlyList<WorkspaceSearchResult>> SearchAsync(
        string workspaceRoot,
        string query,
        WorkspaceSearchScope scope,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(workspaceRoot) || !Directory.Exists(workspaceRoot))
        {
            return [];
        }

        var trimmed = query.Trim();
        var files = await Task.Run(() => EnumerateWorkspaceFiles(workspaceRoot, cancellationToken), cancellationToken)
            .ConfigureAwait(false);

        if (string.IsNullOrEmpty(trimmed))
        {
            // When query is empty, show recently/alphabetically top files for quick browsing.
            return files
                .Take(40)
                .Select(f => new WorkspaceSearchResult(
                    WorkspaceSearchResultKind.File,
                    Path.GetFileName(f.FullPath),
                    f.RelativePath,
                    f.FullPath,
                    0,
                    0,
                    null,
                    0))
                .ToList();
        }

        return await Task.Run(() =>
        {
            var results = new List<WorkspaceSearchResult>();

            if (scope is WorkspaceSearchScope.All or WorkspaceSearchScope.Files)
            {
                var fileMatches = new List<WorkspaceSearchResult>();
                foreach (var file in files)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var fileName = Path.GetFileName(file.FullPath);
                    var nameScore = ScoreMatch(fileName, trimmed);
                    var pathScore = ScoreMatch(file.RelativePath, trimmed);
                    var best = Math.Max(nameScore + 25, pathScore);
                    if (nameScore > 0 || pathScore > 0)
                    {
                        var score = nameScore > 0 ? nameScore + 25 : pathScore;
                        fileMatches.Add(new WorkspaceSearchResult(
                            WorkspaceSearchResultKind.File,
                            fileName,
                            file.RelativePath,
                            file.FullPath,
                            0,
                            0,
                            null,
                            score));
                    }
                }

                results.AddRange(fileMatches.OrderByDescending(r => r.Score).ThenBy(r => r.Title.Length).Take(MaxResultsPerScope));
            }

            if (scope is WorkspaceSearchScope.All or WorkspaceSearchScope.Symbols)
            {
                var symbolMatches = new List<WorkspaceSearchResult>();
                foreach (var file in files)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var ext = Path.GetExtension(file.FullPath);
                    if (!SymbolExtensions.Contains(ext) || file.Size > MaxTextFileSizeBytes)
                    {
                        continue;
                    }

                    foreach (var sym in ExtractSymbols(file.FullPath, file.RelativePath, ext, trimmed, cancellationToken))
                    {
                        symbolMatches.Add(sym);
                    }
                }

                results.AddRange(symbolMatches.OrderByDescending(r => r.Score).ThenBy(r => r.Title.Length).Take(MaxResultsPerScope));
            }

            if ((scope == WorkspaceSearchScope.Text || (scope == WorkspaceSearchScope.All && trimmed.Length >= 2))
                && trimmed.Length >= 2)
            {
                var textMatches = new List<WorkspaceSearchResult>();
                foreach (var file in files)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (textMatches.Count >= MaxResultsPerScope)
                    {
                        break;
                    }

                    var ext = Path.GetExtension(file.FullPath);
                    if (BinaryExtensions.Contains(ext) || file.Size > MaxTextFileSizeBytes)
                    {
                        continue;
                    }

                    SearchTextInFile(file.FullPath, file.RelativePath, trimmed, textMatches, cancellationToken);
                }

                results.AddRange(textMatches);
            }

            return results
                .OrderByDescending(r => r.Score)
                .ThenBy(r => r.Kind)
                .ThenBy(r => r.RelativePath, StringComparer.OrdinalIgnoreCase)
                .ThenBy(r => r.Line)
                .Take(MaxTotalResults)
                .ToList();
        }, cancellationToken).ConfigureAwait(false);
    }

    public static int ScoreMatch(string candidate, string query)
    {
        if (string.IsNullOrEmpty(candidate) || string.IsNullOrEmpty(query))
        {
            return 0;
        }

        if (candidate.Equals(query, StringComparison.OrdinalIgnoreCase))
        {
            return 1000;
        }

        if (candidate.StartsWith(query, StringComparison.OrdinalIgnoreCase))
        {
            return 800 - Math.Min(100, candidate.Length - query.Length);
        }

        var idx = candidate.IndexOf(query, StringComparison.OrdinalIgnoreCase);
        if (idx >= 0)
        {
            var bonus = (idx == 0 || !char.IsLetterOrDigit(candidate[idx - 1])) ? 80 : 0;
            return 500 + bonus - Math.Min(120, idx * 2) - Math.Min(80, candidate.Length - query.Length);
        }

        // CamelHumps / ordered subsequence match (e.g. "sepc" -> "SqlExecutionPlanControl")
        var qIdx = 0;
        var humpsScore = 0;
        var consecutive = 0;
        var lastMatch = -2;

        for (var cIdx = 0; cIdx < candidate.Length && qIdx < query.Length; cIdx++)
        {
            var c = candidate[cIdx];
            var q = query[qIdx];
            var isBoundary = cIdx == 0 || !char.IsLetterOrDigit(candidate[cIdx - 1]) ||
                             (char.IsUpper(c) && char.IsLower(candidate[cIdx - 1]));

            if (char.ToUpperInvariant(c) == char.ToUpperInvariant(q))
            {
                if (cIdx == lastMatch + 1)
                {
                    consecutive++;
                    humpsScore += 18 + consecutive * 4;
                }
                else
                {
                    consecutive = 0;
                    humpsScore += isBoundary ? 24 : 8;
                }

                lastMatch = cIdx;
                qIdx++;
            }
        }

        return qIdx == query.Length ? Math.Clamp(100 + humpsScore - Math.Min(60, candidate.Length / 2), 10, 480) : 0;
    }

    private sealed record IndexedFile(string FullPath, string RelativePath, long Size);

    private static List<IndexedFile> EnumerateWorkspaceFiles(string root, CancellationToken cancellationToken)
    {
        var result = new List<IndexedFile>();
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
                var name = Path.GetFileName(sub);
                if (IgnoredDirectories.Contains(name))
                {
                    continue;
                }

                stack.Push(sub);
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
                var ext = Path.GetExtension(file);
                if (BinaryExtensions.Contains(ext))
                {
                    continue;
                }

                long size = 0;
                try
                {
                    size = new FileInfo(file).Length;
                }
                catch
                {
                    continue;
                }

                result.Add(new IndexedFile(file, Path.GetRelativePath(root, file), size));
            }
        }

        return result;
    }

    private static IEnumerable<WorkspaceSearchResult> ExtractSymbols(
        string fullPath,
        string relativePath,
        string ext,
        string query,
        CancellationToken cancellationToken)
    {
        string[] lines;
        try
        {
            lines = File.ReadAllLines(fullPath);
        }
        catch
        {
            yield break;
        }

        var isSql = ext.Equals(".sql", StringComparison.OrdinalIgnoreCase);

        for (var i = 0; i < lines.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var line = lines[i];
            if (line.Length < 4 || line.Length > 400)
            {
                continue;
            }

            if (isSql)
            {
                var sm = SqlDeclRegex().Match(line);
                if (sm.Success)
                {
                    var name = sm.Groups["name"].Value.Trim();
                    var score = ScoreMatch(name, query);
                    if (score > 0)
                    {
                        var kindText = sm.Groups["kind"].Value.ToUpperInvariant();
                        var kind = kindText is "TABLE" or "VIEW"
                            ? WorkspaceSearchResultKind.Type
                            : WorkspaceSearchResultKind.Member;
                        yield return new WorkspaceSearchResult(
                            kind,
                            name,
                            relativePath,
                            fullPath,
                            i + 1,
                            sm.Groups["name"].Index + 1,
                            line.Trim(),
                            score + 40);
                    }
                }

                continue;
            }

            var tm = TypeDeclRegex().Match(line);
            if (tm.Success)
            {
                var name = tm.Groups["name"].Value;
                var score = ScoreMatch(name, query);
                if (score > 0)
                {
                    var kind = tm.Groups["kind"].Value switch
                    {
                        "interface" => WorkspaceSearchResultKind.Interface,
                        "enum" => WorkspaceSearchResultKind.Enum,
                        _ => WorkspaceSearchResultKind.Type
                    };
                    yield return new WorkspaceSearchResult(
                        kind,
                        name,
                        relativePath,
                        fullPath,
                        i + 1,
                        tm.Groups["name"].Index + 1,
                        line.Trim(),
                        score + 60);
                }

                continue;
            }

            var mm = MethodDeclRegex().Match(line);
            if (mm.Success)
            {
                var name = mm.Groups["name"].Value;
                if (ExcludedMethodNames.Contains(name))
                {
                    continue;
                }

                var score = ScoreMatch(name, query);
                if (score > 0)
                {
                    yield return new WorkspaceSearchResult(
                        WorkspaceSearchResultKind.Member,
                        name,
                        relativePath,
                        fullPath,
                        i + 1,
                        mm.Groups["name"].Index + 1,
                        line.Trim(),
                        score + 20);
                }
            }
        }
    }

    private static void SearchTextInFile(
        string fullPath,
        string relativePath,
        string query,
        List<WorkspaceSearchResult> results,
        CancellationToken cancellationToken)
    {
        try
        {
            using var reader = new StreamReader(fullPath);
            var lineNo = 0;
            string? line;
            while ((line = reader.ReadLine()) is not null)
            {
                cancellationToken.ThrowIfCancellationRequested();
                lineNo++;
                var col = line.IndexOf(query, StringComparison.OrdinalIgnoreCase);
                if (col < 0)
                {
                    continue;
                }

                var preview = line.Trim();
                if (preview.Length > 140)
                {
                    preview = preview[..139] + "…";
                }

                results.Add(new WorkspaceSearchResult(
                    WorkspaceSearchResultKind.Text,
                    Path.GetFileName(fullPath),
                    relativePath,
                    fullPath,
                    lineNo,
                    col + 1,
                    preview,
                    150));

                if (results.Count >= MaxResultsPerScope)
                {
                    return;
                }
            }
        }
        catch
        {
            // Skip unreadable or locked files.
        }
    }
}
