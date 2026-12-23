using System.Diagnostics;
using System.Text;

namespace NetStar.Plugin.GitUtils;

public sealed record GitBlameInfo(string CommitHash, string Author, string Summary);

public sealed record MergeConflictBlock(
    int StartOffset,
    int EndOffset,
    string CurrentLabel,
    string CurrentText,
    string IncomingLabel,
    string IncomingText);

public enum MergeConflictResolution
{
    AcceptCurrent,
    AcceptIncoming,
    AcceptBoth
}

/// <summary>
/// Helpers for inline Git blame annotations and merge conflict detection/resolution.
/// </summary>
public static class GitBlameAndConflictHelper
{
    public static async Task<GitBlameInfo?> GetBlameForLineAsync(
        string filePath,
        int lineNumber,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath) || lineNumber <= 0)
        {
            return null;
        }

        try
        {
            using var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = "git",
                    ArgumentList = { "blame", "-L", $"{lineNumber},{lineNumber}", "--porcelain", "--", filePath },
                    WorkingDirectory = Path.GetDirectoryName(filePath) ?? string.Empty,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                }
            };

            if (!process.Start())
            {
                return null;
            }

            var output = await process.StandardOutput.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            return process.ExitCode == 0 ? ParsePorcelainBlame(output) : null;
        }
        catch
        {
            return null;
        }
    }

    public static GitBlameInfo? ParsePorcelainBlame(string output)
    {
        if (string.IsNullOrWhiteSpace(output))
        {
            return null;
        }

        var lines = output.Replace("\r\n", "\n").Split('\n');
        var header = lines[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var hash = header.Length > 0 && header[0].Length >= 7 ? header[0][..7] : header.FirstOrDefault() ?? string.Empty;
        var author = string.Empty;
        var summary = string.Empty;

        foreach (var line in lines)
        {
            if (line.StartsWith("author ", StringComparison.Ordinal))
            {
                author = line["author ".Length..].Trim();
            }
            else if (line.StartsWith("summary ", StringComparison.Ordinal))
            {
                summary = line["summary ".Length..].Trim();
            }
        }

        return string.IsNullOrEmpty(hash) ? null : new GitBlameInfo(hash, author, summary);
    }

    public static IReadOnlyList<MergeConflictBlock> DetectMergeConflicts(string text)
    {
        var results = new List<MergeConflictBlock>();
        var idx = 0;

        while (idx < text.Length)
        {
            var start = text.IndexOf("<<<<<<<", idx, StringComparison.Ordinal);
            if (start < 0)
            {
                break;
            }

            var startLineEnd = text.IndexOf('\n', start);
            if (startLineEnd < 0)
            {
                break;
            }

            var sep = text.IndexOf("\n=======", startLineEnd, StringComparison.Ordinal);
            if (sep < 0)
            {
                break;
            }

            var sepLineEnd = text.IndexOf('\n', sep + 1);
            if (sepLineEnd < 0)
            {
                break;
            }

            var end = text.IndexOf("\n>>>>>>>", sepLineEnd, StringComparison.Ordinal);
            if (end < 0)
            {
                break;
            }

            var endLineEnd = text.IndexOf('\n', end + 1);
            var blockEnd = endLineEnd >= 0 ? endLineEnd + 1 : text.Length;

            var currentLabel = text[(start + 7)..startLineEnd].Trim();
            var currentText = text[(startLineEnd + 1)..(sep + 1)];
            var incomingLabel = text[(end + 8)..(endLineEnd >= 0 ? endLineEnd : text.Length)].Trim();
            var incomingText = text[(sepLineEnd + 1)..(end + 1)];

            results.Add(new MergeConflictBlock(start, blockEnd, currentLabel, currentText, incomingLabel, incomingText));
            idx = blockEnd;
        }

        return results;
    }

    public static string ResolveConflict(string text, MergeConflictBlock conflict, MergeConflictResolution resolution)
    {
        var replacement = resolution switch
        {
            MergeConflictResolution.AcceptCurrent => conflict.CurrentText,
            MergeConflictResolution.AcceptIncoming => conflict.IncomingText,
            MergeConflictResolution.AcceptBoth => conflict.CurrentText + conflict.IncomingText,
            _ => conflict.CurrentText
        };

        return text.Remove(conflict.StartOffset, conflict.EndOffset - conflict.StartOffset)
            .Insert(conflict.StartOffset, replacement);
    }
}
