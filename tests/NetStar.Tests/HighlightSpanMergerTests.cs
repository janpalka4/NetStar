using NetStar.Core.Editor;
using NetStar.Sdk;
using Xunit;

namespace NetStar.Tests;

public sealed class HighlightSpanMergerTests
{
    [Fact]
    public void Merge_EmptyInputs_ReturnsEmpty()
    {
        Assert.Empty(HighlightSpanMerger.Merge(null, null));
        Assert.Empty(HighlightSpanMerger.Merge([], []));
    }

    [Fact]
    public void Merge_OnlyBase_NormalizesAndSorts()
    {
        var baseSpans = new[]
        {
            new HighlightSpan(10, 4, HighlightClassifications.Number),
            new HighlightSpan(0, 6, HighlightClassifications.Keyword),
            new HighlightSpan(5, 0, HighlightClassifications.Comment),
            new HighlightSpan(-1, 3, HighlightClassifications.String)
        };

        var merged = HighlightSpanMerger.Merge(baseSpans, null);

        Assert.Equal(2, merged.Count);
        Assert.Equal(new HighlightSpan(0, 6, HighlightClassifications.Keyword), merged[0]);
        Assert.Equal(new HighlightSpan(10, 4, HighlightClassifications.Number), merged[1]);
    }

    [Fact]
    public void Merge_OverrideWinsAndSplitsBaseSpan()
    {
        var baseSpans = new[]
        {
            new HighlightSpan(0, 10, HighlightClassifications.Comment)
        };
        var overrideSpans = new[]
        {
            new HighlightSpan(3, 4, HighlightClassifications.Type)
        };

        var merged = HighlightSpanMerger.Merge(baseSpans, overrideSpans);

        Assert.Equal(3, merged.Count);
        Assert.Equal(new HighlightSpan(0, 3, HighlightClassifications.Comment), merged[0]);
        Assert.Equal(new HighlightSpan(3, 4, HighlightClassifications.Type), merged[1]);
        Assert.Equal(new HighlightSpan(7, 3, HighlightClassifications.Comment), merged[2]);
    }

    [Fact]
    public void Merge_OverrideCoveringEntireBase_ReplacesIt()
    {
        var baseSpans = new[]
        {
            new HighlightSpan(2, 5, HighlightClassifications.Keyword)
        };
        var overrideSpans = new[]
        {
            new HighlightSpan(0, 10, HighlightClassifications.Method)
        };

        var merged = HighlightSpanMerger.Merge(baseSpans, overrideSpans);

        Assert.Single(merged);
        Assert.Equal(new HighlightSpan(0, 10, HighlightClassifications.Method), merged[0]);
    }

    [Fact]
    public void Normalize_OverlappingSpans_ProducesNonOverlappingSortedList()
    {
        var spans = new[]
        {
            new HighlightSpan(0, 10, HighlightClassifications.Comment),
            new HighlightSpan(2, 3, HighlightClassifications.Keyword),
            new HighlightSpan(8, 5, HighlightClassifications.String)
        };

        var normalized = HighlightSpanMerger.Normalize(spans);

        Assert.Equal(2, normalized.Count);
        Assert.Equal(new HighlightSpan(0, 10, HighlightClassifications.Comment), normalized[0]);
        Assert.Equal(new HighlightSpan(10, 3, HighlightClassifications.String), normalized[1]);
    }

    [Fact]
    public void ShiftForEdit_PreservesBefore_ShiftsAfter_DropsOverlapping()
    {
        var spans = new[]
        {
            new HighlightSpan(0, 7, HighlightClassifications.Type),    // před úpravou
            new HighlightSpan(10, 5, HighlightClassifications.Method), // zasaženo úpravou
            new HighlightSpan(20, 6, HighlightClassifications.Type)    // za úpravou
        };

        // Na pozici 12 vložíme 3 znaky a 1 smažeme (delta = +2).
        var shifted = HighlightSpanMerger.ShiftForEdit(spans, editOffset: 12, removedLength: 1, insertedLength: 3);

        Assert.Equal(2, shifted.Count);
        Assert.Equal(new HighlightSpan(0, 7, HighlightClassifications.Type), shifted[0]);
        Assert.Equal(new HighlightSpan(22, 6, HighlightClassifications.Type), shifted[1]);
    }
}
