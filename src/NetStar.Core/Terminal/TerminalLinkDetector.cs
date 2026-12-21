using System.Text.RegularExpressions;

namespace NetStar.Core.Terminal;

public enum TerminalLinkKind
{
    Url,
    File
}

public sealed record TerminalLink(
    int Start,
    int Length,
    TerminalLinkKind Kind,
    string Target,
    int Line = 1,
    int Column = 1);

/// <summary>
/// Detects clickable HTTP(S) URLs and source file references (including <c>file://</c>,
/// <c>path:line:col</c>, and <c>path(line,col)</c> formats) inside terminal or output lines.
/// </summary>
public static partial class TerminalLinkDetector
{
    private static readonly char[] TrailingPunctuation = [')', ']', '}', '>', ',', ';', '.', '\'', '"'];

    public static IReadOnlyList<TerminalLink> Detect(string? text, string? workingDirectory = null)
    {
        if (string.IsNullOrEmpty(text))
        {
            return [];
        }

        var results = new List<TerminalLink>();
        var occupied = new List<(int Start, int End)>();

        bool Overlaps(int start, int length)
        {
            var end = start + length;
            foreach (var (s, e) in occupied)
            {
                if (start < e && end > s)
                {
                    return true;
                }
            }

            return false;
        }

        // 1. file:// URIs (e.g. file:///home/user/App.cs#L12)
        foreach (Match m in FileUriRegex().Matches(text))
        {
            var raw = TrimTrailingPunctuation(m.Value, out var trimCount);
            var len = m.Length - trimCount;
            if (len <= 0 || Overlaps(m.Index, len))
            {
                continue;
            }

            if (TryParseFileUri(raw, out var path, out var line, out var col))
            {
                results.Add(new TerminalLink(m.Index, len, TerminalLinkKind.File, path, line, col));
                occupied.Add((m.Index, m.Index + len));
            }
        }

        // 2. HTTP / HTTPS URLs
        foreach (Match m in UrlRegex().Matches(text))
        {
            var raw = TrimTrailingPunctuation(m.Value, out var trimCount);
            var len = m.Length - trimCount;
            if (len <= 0 || Overlaps(m.Index, len))
            {
                continue;
            }

            results.Add(new TerminalLink(m.Index, len, TerminalLinkKind.Url, raw));
            occupied.Add((m.Index, m.Index + len));
        }

        // 3. File paths (absolute POSIX/Windows or relative with extension) + optional line/col
        foreach (Match m in FilePathRegex().Matches(text))
        {
            var start = m.Index;
            var len = m.Length;
            if (len <= 0 || Overlaps(start, len))
            {
                continue;
            }

            var path = m.Groups["path"].Value;
            if (string.IsNullOrWhiteSpace(path))
            {
                continue;
            }

            // Avoid matching URL-like fragments (e.g. "foo.com/bar") or bare numbers.
            if (path.StartsWith("//", StringComparison.Ordinal))
            {
                continue;
            }

            var resolved = ResolvePath(path, workingDirectory);
            var line = ParsePositiveInt(m.Groups["line"].Value, m.Groups["line2"].Value, fallback: 1);
            var col = ParsePositiveInt(m.Groups["col"].Value, m.Groups["col2"].Value, fallback: 1);

            // Only treat a relative path without line number as a link if it actually exists on disk.
            if (m.Groups["line"].Length == 0 && m.Groups["line2"].Length == 0 && !File.Exists(resolved))
            {
                continue;
            }

            results.Add(new TerminalLink(start, len, TerminalLinkKind.File, resolved, line, col));
            occupied.Add((start, start + len));
        }

        results.Sort((a, b) => a.Start.CompareTo(b.Start));
        return results;
    }

    private static string ResolvePath(string path, string? workingDirectory)
    {
        if (Path.IsPathRooted(path))
        {
            return path;
        }

        if (!string.IsNullOrWhiteSpace(workingDirectory))
        {
            var baseDir = Directory.Exists(workingDirectory)
                ? workingDirectory
                : Path.GetDirectoryName(workingDirectory);
            if (!string.IsNullOrWhiteSpace(baseDir))
            {
                return Path.GetFullPath(Path.Combine(baseDir, path));
            }
        }

        return path;
    }

    private static bool TryParseFileUri(string raw, out string path, out int line, out int col)
    {
        path = string.Empty;
        line = 1;
        col = 1;

        if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri) || !uri.IsFile)
        {
            return false;
        }

        path = uri.LocalPath;
        var fragment = uri.Fragment;
        if (!string.IsNullOrEmpty(fragment))
        {
            var fm = FragmentLineRegex().Match(fragment);
            if (fm.Success)
            {
                line = ParsePositiveInt(fm.Groups["line"].Value, null, 1);
                col = ParsePositiveInt(fm.Groups["col"].Value, null, 1);
            }
        }

        return !string.IsNullOrWhiteSpace(path);
    }

    private static int ParsePositiveInt(string? a, string? b, int fallback)
    {
        if (int.TryParse(a, out var va) && va > 0) return va;
        if (int.TryParse(b, out var vb) && vb > 0) return vb;
        return fallback;
    }

    private static string TrimTrailingPunctuation(string value, out int trimmedCount)
    {
        var end = value.Length;
        while (end > 0 && Array.IndexOf(TrailingPunctuation, value[end - 1]) >= 0)
        {
            end--;
        }

        trimmedCount = value.Length - end;
        return trimmedCount == 0 ? value : value[..end];
    }

    [GeneratedRegex(@"file://[^\s<>""'\]]+", RegexOptions.IgnoreCase)]
    private static partial Regex FileUriRegex();

    [GeneratedRegex(@"https?://[^\s<>""'\]]+", RegexOptions.IgnoreCase)]
    private static partial Regex UrlRegex();

    [GeneratedRegex(
        @"(?<![A-Za-z0-9_:/\\])(?<path>(?:[A-Za-z]:\\|/)?(?:[A-Za-z0-9_.\-]+[/\\])*[A-Za-z0-9_.\-]+\.[A-Za-z0-9]{1,10})(?:(?::(?:line\s+|řádek\s+)?(?<line>\d+)(?::(?<col>\d+))?)|\((?<line2>\d+)(?:,\s*(?<col2>\d+))?\))?",
        RegexOptions.IgnoreCase)]
    private static partial Regex FilePathRegex();

    [GeneratedRegex(@"^#L(?<line>\d+)(?:C(?<col>\d+))?", RegexOptions.IgnoreCase)]
    private static partial Regex FragmentLineRegex();
}
