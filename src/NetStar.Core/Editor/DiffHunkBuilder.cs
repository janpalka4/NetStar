namespace NetStar.Core.Editor;

public sealed record DiffHunk(
    int Index,
    int OldStartLine,
    int OldCount,
    int NewStartLine,
    IReadOnlyList<string> RemovedLines,
    IReadOnlyList<string> AddedLines);

/// <summary>
/// Builds toggleable per-hunk diffs between two text versions and reconstructs the resulting text
/// using only the accepted hunks.
/// </summary>
public static class DiffHunkBuilder
{
    public static IReadOnlyList<DiffHunk> BuildHunks(string beforeText, string afterText)
    {
        var beforeLines = beforeText.Replace("\r\n", "\n").Split('\n');
        var afterLines = afterText.Replace("\r\n", "\n").Split('\n');

        var hunks = new List<DiffHunk>();
        var i = 0;
        var j = 0;
        var index = 0;

        while (i < beforeLines.Length || j < afterLines.Length)
        {
            if (i < beforeLines.Length && j < afterLines.Length && beforeLines[i] == afterLines[j])
            {
                i++;
                j++;
                continue;
            }

            var oldStart = i;
            var newStart = j;
            var removed = new List<string>();
            var added = new List<string>();

            // Simple resync scan up to 12 lines ahead.
            while (i < beforeLines.Length || j < afterLines.Length)
            {
                if (i < beforeLines.Length && j < afterLines.Length && beforeLines[i] == afterLines[j])
                {
                    break;
                }

                var matched = false;
                for (var look = 1; look <= 12; look++)
                {
                    if (i + look < beforeLines.Length && j < afterLines.Length && beforeLines[i + look] == afterLines[j])
                    {
                        for (var k = 0; k < look; k++) removed.Add(beforeLines[i + k]);
                        i += look;
                        matched = true;
                        break;
                    }

                    if (j + look < afterLines.Length && i < beforeLines.Length && beforeLines[i] == afterLines[j + look])
                    {
                        for (var k = 0; k < look; k++) added.Add(afterLines[j + k]);
                        j += look;
                        matched = true;
                        break;
                    }
                }

                if (matched)
                {
                    break;
                }

                if (i < beforeLines.Length) removed.Add(beforeLines[i++]);
                if (j < afterLines.Length) added.Add(afterLines[j++]);
            }

            hunks.Add(new DiffHunk(index++, oldStart, removed.Count, newStart, removed, added));
        }

        return hunks;
    }

    public static string ApplyAcceptedHunks(
        string beforeText,
        IReadOnlyList<DiffHunk> hunks,
        IReadOnlySet<int> acceptedIndices)
    {
        var lineEnding = beforeText.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var lines = beforeText.Replace("\r\n", "\n").Split('\n').ToList();

        foreach (var hunk in hunks.OrderByDescending(h => h.OldStartLine))
        {
            if (!acceptedIndices.Contains(hunk.Index))
            {
                continue;
            }

            var start = Math.Clamp(hunk.OldStartLine, 0, lines.Count);
            var removeCount = Math.Clamp(hunk.OldCount, 0, lines.Count - start);
            if (removeCount > 0)
            {
                lines.RemoveRange(start, removeCount);
            }

            if (hunk.AddedLines.Count > 0)
            {
                lines.InsertRange(start, hunk.AddedLines);
            }
        }

        return string.Join(lineEnding, lines);
    }
}
