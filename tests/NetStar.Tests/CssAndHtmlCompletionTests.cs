using NetStar.Core.Editor;
using NetStar.Plugin.Css;
using NetStar.Plugin.Html;
using Xunit;

namespace NetStar.Tests;

public sealed class CssAndHtmlCompletionTests
{
    [Fact]
    public async Task CssCompletion_SuggestsPropertiesValuesVarsAtRulesAndPseudo()
    {
        var provider = new CssCompletionProvider();

        // Property name
        var propDoc = new TextDocument(".card { dis", "style.css", "css");
        var props = await provider.GetCompletionsAsync(propDoc, propDoc.Length, CancellationToken.None);
        Assert.Contains(props, c => c.Label == "display" && c.InsertText == "display: ");

        // Property value
        var valDoc = new TextDocument(".card { display: fl", "style.css", "css");
        var vals = await provider.GetCompletionsAsync(valDoc, valDoc.Length, CancellationToken.None);
        Assert.Contains(vals, c => c.Label == "flex");

        // Color value
        var colorDoc = new TextDocument(".card { color: trans", "style.css", "css");
        var colors = await provider.GetCompletionsAsync(colorDoc, colorDoc.Length, CancellationToken.None);
        Assert.Contains(colors, c => c.Label == "transparent");

        // CSS variable inside var(...)
        var varDoc = new TextDocument(":root { --accent-bg: #fff; } .card { color: var(--acc", "style.css", "css");
        var vars = await provider.GetCompletionsAsync(varDoc, varDoc.Length, CancellationToken.None);
        Assert.Contains(vars, c => c.Label == "--accent-bg");

        // At-rule
        var atDoc = new TextDocument("@me", "style.css", "css");
        var ats = await provider.GetCompletionsAsync(atDoc, atDoc.Length, CancellationToken.None);
        Assert.Contains(ats, c => c.Label == "@media");

        // Pseudo-class
        var pseudoDoc = new TextDocument("a:hov", "style.css", "css");
        var pseudos = await provider.GetCompletionsAsync(pseudoDoc, pseudoDoc.Length, CancellationToken.None);
        Assert.Contains(pseudos, c => c.Label == ":hover");
    }

    [Fact]
    public async Task HtmlCompletion_SuggestsTagsClosingTagsAttributesAndValues()
    {
        var provider = new HtmlCompletionProvider();

        // Opening tag
        var tagDoc = new TextDocument("<se", "index.html", "html");
        var tags = await provider.GetCompletionsAsync(tagDoc, tagDoc.Length, CancellationToken.None);
        Assert.Contains(tags, c => c.Label == "section");

        // Smart closing tag
        var closeDoc = new TextDocument("<div><span>hello</", "index.html", "html");
        var close = await provider.GetCompletionsAsync(closeDoc, closeDoc.Length, CancellationToken.None);
        Assert.Equal("span", close[0].Label);
        Assert.Equal("span>", close[0].InsertText);

        // Tag-specific attribute (and filters out already-used attribute)
        var attrDoc = new TextDocument("<input type=\"text\" req", "index.html", "html");
        var attrs = await provider.GetCompletionsAsync(attrDoc, attrDoc.Length, CancellationToken.None);
        Assert.Contains(attrs, c => c.Label == "required");
        Assert.DoesNotContain(attrs, c => c.Label == "type");

        // Attribute value enumeration
        var valDoc = new TextDocument("<input type=\"pass", "index.html", "html");
        var vals = await provider.GetCompletionsAsync(valDoc, valDoc.Length, CancellationToken.None);
        Assert.Contains(vals, c => c.Label == "password");
    }
}
