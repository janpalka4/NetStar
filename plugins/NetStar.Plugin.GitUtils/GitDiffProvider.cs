using System.Diagnostics;
using System.Text.RegularExpressions;
using NetStar.Sdk;

namespace NetStar.Plugin.GitUtils;

/// <summary>
/// Parses <c>git diff -U0 -- &lt;file&gt;</c> output into per-line gutter change markers
/// (<see cref="LineChangeKind.Added"/>, <see cref="LineChangeKind.Modified"/>, <see cref="LineChangeKind.Deleted"/>).
/// </summary>
public sealed class GitDiffProvider : IGitDiffProvider
{
    private static readonly Regex HunkRegex = new(
        @"^@@ -(?<oldStart>\d+)(?:,(?<oldCount>\d+))? \+(?<newStart>\d+)(?:,(?<newCount>\d+))? @@",
        RegexOptions.Compiled);

    public async Task<IReadOnlyList<LineChangeMarker>> GetLineChangesAsync(
        string filePath,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return [];
        }

        var dir = Path.GetDirectoryName(filePath);
        if (string.IsNullOrWhiteSpace(dir))
        {
            return [];
        }

        try
        {
            using var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = "git",
                    ArgumentList = { "diff", "-U0", "--no-color", "--", filePath },
                    WorkingDirectory = dir,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                }
            };

            if (!process.Start())
            {
                return [];
            }

            var output = await process.StandardOutput.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            if (process.ExitCode != 0 || string.IsNullOrWhiteSpace(output))
            {
                return [];
            }

            return ParseUnifiedDiff(output);
        }
        catch
        {
            return [];
        }
    }

    public static IReadOnlyList<LineChangeMarker> ParseUnifiedDiff(string diffOutput)
    {
        var markers = new List<LineChangeMarker>();
        foreach (var rawLine in diffOutput.Split('\n'))
        {
            var match = HunkRegex.Match(rawLine);
            if (!match.Success)
            {
                continue;
            }

            var oldCount = match.Groups["oldCount"].Success ? int.Parse(match.Groups["oldCount"].Value) : 1;
            var newStart = int.Parse(match.Groups["newStart"].Value);
            var newCount = match.Groups["newCount"].Success ? int.Parse(match.Groups["newCount"].Value) : 1;

            if (newCount == 0 && oldCount > 0)
            {
                markers.Add(new LineChangeMarker(Math.Max(1, newStart), LineChangeKind.Deleted));
            }
            else if (oldCount == 0 && newCount > 0)
            {
                for (var i = 0; i < newCount; i++)
                {
                    markers.Add(new LineChangeMarker(newStart + i, LineChangeKind.Added));
                }
            }
            else
            {
                for (var i = 0; i < newCount; i++)
                {
                    markers.Add(new LineChangeMarker(newStart + i, LineChangeKind.Modified));
                }
            }
        }

        return markers;
    }
}
