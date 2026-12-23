namespace NetStar.Core.Editor;

/// <summary>
/// Manages secondary carets for multi-cursor editing (<c>Alt+Click</c>, select next occurrence, batch insert/delete).
/// </summary>
public sealed class MultiCursorState
{
    private readonly List<int> _extraCarets = [];

    public IReadOnlyList<int> ExtraCarets => _extraCarets;
    public bool HasExtraCarets => _extraCarets.Count > 0;

    public void AddCaret(int offset)
    {
        if (offset >= 0 && !_extraCarets.Contains(offset))
        {
            _extraCarets.Add(offset);
            _extraCarets.Sort();
        }
    }

    public void Clear() => _extraCarets.Clear();

    /// <summary>
    /// Inserts <paramref name="text"/> at <paramref name="primaryCaret"/> and all secondary carets simultaneously,
    /// returning the updated primary caret offset.
    /// </summary>
    public int InsertAtAllCarets(TextDocument document, int primaryCaret, string text)
    {
        ArgumentNullException.ThrowIfNull(document);
        var all = _extraCarets.Append(primaryCaret).Distinct().OrderByDescending(o => o).ToList();
        var primaryDelta = 0;

        document.BeginUndoGroup();
        try
        {
            foreach (var offset in all)
            {
                var clamped = Math.Clamp(offset, 0, document.Length);
                document.Insert(clamped, text);
                if (clamped <= primaryCaret)
                {
                    primaryDelta += text.Length;
                }
            }
        }
        finally
        {
            document.EndUndoGroup();
        }

        for (var i = 0; i < _extraCarets.Count; i++)
        {
            var delta = all.Count(o => o <= _extraCarets[i]) * text.Length;
            _extraCarets[i] = Math.Clamp(_extraCarets[i] + delta, 0, document.Length);
        }

        return Math.Clamp(primaryCaret + primaryDelta, 0, document.Length);
    }

    /// <summary>
    /// Deletes the character immediately before <paramref name="primaryCaret"/> and all secondary carets simultaneously.
    /// </summary>
    public int BackspaceAtAllCarets(TextDocument document, int primaryCaret)
    {
        ArgumentNullException.ThrowIfNull(document);
        var all = _extraCarets.Append(primaryCaret).Distinct().OrderByDescending(o => o).ToList();
        var primaryDelta = 0;

        document.BeginUndoGroup();
        try
        {
            foreach (var offset in all)
            {
                if (offset <= 0 || offset > document.Length)
                {
                    continue;
                }

                var delLen = offset >= 2 && document.GetText(offset - 2, 2) == "\r\n" ? 2 : 1;
                document.Delete(offset - delLen, delLen);
                if (offset <= primaryCaret)
                {
                    primaryDelta -= delLen;
                }
            }
        }
        finally
        {
            document.EndUndoGroup();
        }

        for (var i = 0; i < _extraCarets.Count; i++)
        {
            var removedBefore = all.Count(o => o > 0 && o <= _extraCarets[i]);
            _extraCarets[i] = Math.Clamp(_extraCarets[i] - removedBefore, 0, document.Length);
        }

        return Math.Clamp(primaryCaret + primaryDelta, 0, document.Length);
    }

    /// <summary>
    /// Deletes the character immediately after <paramref name="primaryCaret"/> and all secondary carets simultaneously.
    /// </summary>
    public int DeleteAtAllCarets(TextDocument document, int primaryCaret)
    {
        ArgumentNullException.ThrowIfNull(document);
        var all = _extraCarets.Append(primaryCaret).Distinct().OrderByDescending(o => o).ToList();
        var primaryDelta = 0;

        document.BeginUndoGroup();
        try
        {
            foreach (var offset in all)
            {
                if (offset < 0 || offset >= document.Length)
                {
                    continue;
                }

                var delLen = offset + 1 < document.Length && document.GetText(offset, 2) == "\r\n" ? 2 : 1;
                document.Delete(offset, delLen);
                if (offset < primaryCaret)
                {
                    primaryDelta -= delLen;
                }
            }
        }
        finally
        {
            document.EndUndoGroup();
        }

        for (var i = 0; i < _extraCarets.Count; i++)
        {
            var removedBefore = all.Count(o => o < _extraCarets[i] && o < document.Length);
            _extraCarets[i] = Math.Clamp(_extraCarets[i] - removedBefore, 0, document.Length);
        }

        return Math.Clamp(primaryCaret + primaryDelta, 0, document.Length);
    }

    /// <summary>
    /// Finds the next occurrence of <paramref name="needle"/> starting after <paramref name="afterOffset"/>
    /// (wrapping around to start of document) and adds its end offset as a secondary caret.
    /// </summary>
    public int? FindNextOccurrence(string text, string needle, int afterOffset)
    {
        if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(needle))
        {
            return null;
        }

        var idx = text.IndexOf(needle, Math.Clamp(afterOffset, 0, text.Length), StringComparison.Ordinal);
        if (idx < 0)
        {
            idx = text.IndexOf(needle, 0, StringComparison.Ordinal);
        }

        return idx >= 0 ? idx : null;
    }
}
