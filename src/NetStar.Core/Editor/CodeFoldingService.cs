namespace NetStar.Core.Editor;

public enum FoldingRegionKind
{
    Braces,
    Region,
    Usings,
    Comment
}

public sealed record FoldingRegion(int StartLine, int EndLine, FoldingRegionKind Kind, string Placeholder = "...");

/// <summary>
/// Computes foldable code regions (<c>{...}</c>, <c>#region/#endregion</c>, consecutive <c>using</c> blocks,
/// and multi-line comments) without language-specific dependencies.
/// </summary>
public static class CodeFoldingService
{
    public static IReadOnlyList<FoldingRegion> ComputeRegions(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return [];
        }

        var lines = text.Replace("\r\n", "\n").Split('\n');
        var regions = new List<FoldingRegion>();
        var braceStack = new Stack<int>();
        var regionStack = new Stack<(int Line, string Label)>();
        var usingStart = -1;
        var usingEnd = -1;
        var commentStart = -1;

        for (var i = 0; i < lines.Length; i++)
        {
            var trimmed = lines[i].Trim();

            // Using directive block folding.
            if (trimmed.StartsWith("using ", StringComparison.Ordinal) && trimmed.EndsWith(';'))
            {
                if (usingStart < 0) usingStart = i;
                usingEnd = i;
            }
            else if (trimmed.Length > 0 && usingStart >= 0)
            {
                if (usingEnd > usingStart)
                {
                    regions.Add(new FoldingRegion(usingStart, usingEnd, FoldingRegionKind.Usings, "using ..."));
                }

                usingStart = -1;
                usingEnd = -1;
            }

            // #region / #endregion folding.
            if (trimmed.StartsWith("#region", StringComparison.Ordinal))
            {
                var label = trimmed.Length > 7 ? trimmed[7..].Trim() : "#region";
                regionStack.Push((i, string.IsNullOrEmpty(label) ? "#region" : label));
            }
            else if (trimmed.StartsWith("#endregion", StringComparison.Ordinal) && regionStack.Count > 0)
            {
                var (startLine, label) = regionStack.Pop();
                if (i > startLine)
                {
                    regions.Add(new FoldingRegion(startLine, i, FoldingRegionKind.Region, label));
                }
            }

            // Multi-line comment folding.
            if (trimmed.StartsWith("/*", StringComparison.Ordinal) && !trimmed.Contains("*/", StringComparison.Ordinal))
            {
                commentStart = i;
            }
            else if (commentStart >= 0 && trimmed.Contains("*/", StringComparison.Ordinal))
            {
                if (i > commentStart)
                {
                    regions.Add(new FoldingRegion(commentStart, i, FoldingRegionKind.Comment, "/* ... */"));
                }

                commentStart = -1;
            }

            // Brace folding.
            foreach (var ch in lines[i])
            {
                if (ch == '{')
                {
                    braceStack.Push(i);
                }
                else if (ch == '}' && braceStack.Count > 0)
                {
                    var openLine = braceStack.Pop();
                    if (i > openLine)
                    {
                        regions.Add(new FoldingRegion(openLine, i, FoldingRegionKind.Braces));
                    }
                }
            }
        }

        if (usingStart >= 0 && usingEnd > usingStart)
        {
            regions.Add(new FoldingRegion(usingStart, usingEnd, FoldingRegionKind.Usings, "using ..."));
        }

        return regions.OrderBy(r => r.StartLine).ToList();
    }
}
