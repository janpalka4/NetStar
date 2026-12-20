using NetStar.Sdk;

namespace NetStar.Core.Editor;

/// <summary>
/// Slučuje vrstvy zvýrazňování syntaxe (Vrstva 0: rychlý základ, Vrstva 1: asynchronní sémantický přepis)
/// do seřazeného, nepřekrývajícího se seznamu <see cref="HighlightSpan"/>.
/// </summary>
public static class HighlightSpanMerger
{
    public static IReadOnlyList<HighlightSpan> Merge(
        IReadOnlyList<HighlightSpan>? baseSpans,
        IReadOnlyList<HighlightSpan>? overrideSpans)
    {
        var hasBase = baseSpans is { Count: > 0 };
        var hasOverride = overrideSpans is { Count: > 0 };

        if (!hasBase && !hasOverride)
        {
            return [];
        }

        if (!hasOverride)
        {
            return Normalize(baseSpans!);
        }

        var normalizedOverrides = Normalize(overrideSpans!);
        if (!hasBase || normalizedOverrides.Count == 0)
        {
            return normalizedOverrides.Count > 0 ? normalizedOverrides : Normalize(baseSpans!);
        }

        var normalizedBase = Normalize(baseSpans!);
        if (normalizedBase.Count == 0)
        {
            return normalizedOverrides;
        }

        var result = new List<HighlightSpan>(normalizedBase.Count + normalizedOverrides.Count);
        var overrideIndex = 0;

        foreach (var baseSpan in normalizedBase)
        {
            var currentStart = baseSpan.Start;
            var baseEnd = baseSpan.Start + baseSpan.Length;

            while (overrideIndex < normalizedOverrides.Count)
            {
                var ov = normalizedOverrides[overrideIndex];
                var ovEnd = ov.Start + ov.Length;

                // Přepis končí před aktuálním základem -> emituj přepis a posuň se dál.
                if (ovEnd <= currentStart)
                {
                    result.Add(ov);
                    overrideIndex++;
                    continue;
                }

                // Přepis začíná až za aktuálním základem -> zbytek základu je nedotčený.
                if (ov.Start >= baseEnd)
                {
                    break;
                }

                // Viditelná část základu před začátkem přepisu.
                if (ov.Start > currentStart)
                {
                    result.Add(new HighlightSpan(currentStart, ov.Start - currentStart, baseSpan.Classification));
                }

                // Přepis vyhrává nad překrytou částí základu.
                result.Add(ov);
                overrideIndex++;
                currentStart = Math.Max(currentStart, ovEnd);

                if (currentStart >= baseEnd)
                {
                    break;
                }
            }

            if (currentStart < baseEnd)
            {
                result.Add(new HighlightSpan(currentStart, baseEnd - currentStart, baseSpan.Classification));
            }
        }

        // Zbývající přepisy za posledním základním spanem.
        while (overrideIndex < normalizedOverrides.Count)
        {
            result.Add(normalizedOverrides[overrideIndex]);
            overrideIndex++;
        }

        return result;
    }

    public static IReadOnlyList<HighlightSpan> Normalize(IReadOnlyList<HighlightSpan> spans)
    {
        if (spans.Count == 0)
        {
            return [];
        }

        var valid = new List<HighlightSpan>(spans.Count);
        for (var i = 0; i < spans.Count; i++)
        {
            var span = spans[i];
            if (span.Length > 0 && span.Start >= 0 && !string.IsNullOrEmpty(span.Classification))
            {
                valid.Add(span);
            }
        }

        if (valid.Count <= 1)
        {
            return valid;
        }

        valid.Sort(static (a, b) =>
        {
            var cmp = a.Start.CompareTo(b.Start);
            return cmp != 0 ? cmp : b.Length.CompareTo(a.Length);
        });

        var result = new List<HighlightSpan>(valid.Count);
        var lastEnd = 0;

        for (var i = 0; i < valid.Count; i++)
        {
            var span = valid[i];
            var start = Math.Max(span.Start, lastEnd);
            var end = span.Start + span.Length;
            if (end <= start)
            {
                continue;
            }

            result.Add(new HighlightSpan(start, end - start, span.Classification));
            lastEnd = end;
        }

        return result;
    }

    /// <summary>
    /// Posune existující spany po úpravě textu, aby během asynchronní analýzy na pozadí
    /// neproblikávaly sémantické barvy (třídy, metody) zpět na bílou.
    /// Spany zasažené samotnou úpravou se zahodí a znovu je dodá nová analýza.
    /// </summary>
    public static IReadOnlyList<HighlightSpan> ShiftForEdit(
        IReadOnlyList<HighlightSpan>? spans,
        int editOffset,
        int removedLength,
        int insertedLength)
    {
        if (spans is null || spans.Count == 0)
        {
            return [];
        }

        var editEnd = editOffset + removedLength;
        var delta = insertedLength - removedLength;
        var result = new List<HighlightSpan>(spans.Count);

        for (var i = 0; i < spans.Count; i++)
        {
            var span = spans[i];
            var spanEnd = span.Start + span.Length;

            if (spanEnd <= editOffset)
            {
                result.Add(span);
            }
            else if (span.Start >= editEnd)
            {
                var shiftedStart = span.Start + delta;
                if (shiftedStart >= 0)
                {
                    result.Add(new HighlightSpan(shiftedStart, span.Length, span.Classification));
                }
            }
            // Span překrývající upravované místo zahodíme -> přepočítá se novou vrstvou.
        }

        return result;
    }
}
