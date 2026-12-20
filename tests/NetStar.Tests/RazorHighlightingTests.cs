using NetStar.Core.Editor;
using NetStar.Plugin.CSharp;
using NetStar.Sdk;
using Xunit;

namespace NetStar.Tests;

public sealed class RazorHighlightingTests
{
    [Fact]
    public void RazorSyntaxHighlighter_HighlightsDirectivesCommentsMarkupAndCodeBlock()
    {
        var source = """
            @page "/counter"
            @* Razor comment *@
            <PageTitle>Counter</PageTitle>
            <button class="btn" @onclick="IncrementCount">Click me</button>
            <p>Current count: @currentCount</p>
            @code {
                private int currentCount = 0;
                private void IncrementCount() => currentCount++;
            }
            """;

        var highlighter = new RazorSyntaxHighlighter(new CSharpSyntaxHighlighter());
        var doc = new TextDocument(source, "Counter.razor", "razor");
        var spans = highlighter.GetSyntaxHighlights(doc);

        string Slice(HighlightSpan s) => source.Substring(s.Start, s.Length);

        Assert.Contains(spans, s => Slice(s) == "@page" && s.Classification == HighlightClassifications.Keyword);
        Assert.Contains(spans, s => Slice(s) == "\"/counter\"" && s.Classification == HighlightClassifications.String);
        Assert.Contains(spans, s => Slice(s) == "@* Razor comment *@" && s.Classification == HighlightClassifications.Comment);
        Assert.Contains(spans, s => Slice(s) == "<PageTitle" && s.Classification == HighlightClassifications.Type);
        Assert.Contains(spans, s => Slice(s) == "<button" && s.Classification == HighlightClassifications.Tag);
        Assert.Contains(spans, s => Slice(s) == "@onclick" && s.Classification == HighlightClassifications.Keyword);
        Assert.Contains(spans, s => Slice(s) == "@code" && s.Classification == HighlightClassifications.Keyword);
        Assert.Contains(spans, s => Slice(s) == "private" && s.Classification == HighlightClassifications.Keyword);
        Assert.Contains(spans, s => Slice(s) == "0" && s.Classification == HighlightClassifications.Number);
    }

    [Fact]
    public void RazorSyntaxHighlighter_HighlightsEmbeddedStyleCss()
    {
        var source = """
            <style>
                .card { color: #fafafa; padding: 12px; }
            </style>
            """;

        var highlighter = new RazorSyntaxHighlighter(new CSharpSyntaxHighlighter());
        var doc = new TextDocument(source, "Index.cshtml", "razor");
        var spans = highlighter.GetSyntaxHighlights(doc);

        string Slice(HighlightSpan s) => source.Substring(s.Start, s.Length);

        Assert.Contains(spans, s => Slice(s) == ".card" && s.Classification == HighlightClassifications.Type);
        Assert.Contains(spans, s => Slice(s) == "color" && s.Classification == HighlightClassifications.Property);
        Assert.Contains(spans, s => Slice(s) == "#fafafa" && s.Classification == HighlightClassifications.Method);
        Assert.Contains(spans, s => Slice(s) == "12px" && s.Classification == HighlightClassifications.Number);
    }
}
