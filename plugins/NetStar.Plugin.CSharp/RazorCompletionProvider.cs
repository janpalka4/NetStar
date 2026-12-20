using NetStar.Sdk;

namespace NetStar.Plugin.CSharp;

/// <summary>
/// Provides context-aware autocompletion for <c>.razor</c> and <c>.cshtml</c> files:
/// Razor directives after <c>@</c>, HTML tags &amp; Blazor components after <c>&lt;</c>,
/// HTML/Razor attributes inside opening tags, and Roslyn C# completions inside <c>@code</c> / <c>@{ }</c> blocks.
/// </summary>
public sealed class RazorCompletionProvider : ICompletionProvider
{
    private readonly CSharpCompletionProvider? _csharpCompletionProvider;
    private readonly CSharpWorkspaceService? _workspaceService;

    private static readonly CompletionItem[] RazorDirectives =
    [
        new("@page", "@page ", "Razor directive — route template"),
        new("@using", "@using ", "Razor directive — import namespace"),
        new("@inject", "@inject ", "Razor directive — inject service"),
        new("@model", "@model ", "Razor directive — view model type"),
        new("@code", "@code {\n    \n}", "Razor directive — component C# code block"),
        new("@functions", "@functions {\n    \n}", "Razor directive — functions block"),
        new("@inherits", "@inherits ", "Razor directive — base class"),
        new("@implements", "@implements ", "Razor directive — implement interface"),
        new("@layout", "@layout ", "Razor directive — component layout"),
        new("@rendermode", "@rendermode ", "Blazor directive — render mode"),
        new("@attribute", "@attribute ", "Razor directive — class attribute"),
        new("@typeparam", "@typeparam ", "Razor directive — generic type parameter"),
        new("@namespace", "@namespace ", "Razor directive — component namespace"),
        new("@section", "@section ", "Razor directive — named layout section"),
        new("@if", "@if () {\n    \n}", "Razor control flow"),
        new("@else", "@else {\n    \n}", "Razor control flow"),
        new("@foreach", "@foreach (var item in ) {\n    \n}", "Razor control flow"),
        new("@for", "@for (var i = 0; i < ; i++) {\n    \n}", "Razor control flow"),
        new("@while", "@while () {\n    \n}", "Razor control flow"),
        new("@switch", "@switch () {\n    \n}", "Razor control flow"),
        new("@try", "@try {\n    \n}", "Razor control flow"),
        new("@addTagHelper", "@addTagHelper ", "MVC directive — register tag helper"),
        new("@removeTagHelper", "@removeTagHelper ", "MVC directive — unregister tag helper")
    ];

    private static readonly CompletionItem[] HtmlAndBlazorTags =
    [
        // HTML tags
        new("div", "div", "HTML element"),
        new("span", "span", "HTML element"),
        new("p", "p", "HTML element"),
        new("h1", "h1", "HTML heading"),
        new("h2", "h2", "HTML heading"),
        new("h3", "h3", "HTML heading"),
        new("h4", "h4", "HTML heading"),
        new("button", "button", "HTML element"),
        new("a", "a", "HTML anchor"),
        new("input", "input", "HTML input"),
        new("form", "form", "HTML form"),
        new("label", "label", "HTML label"),
        new("select", "select", "HTML select"),
        new("option", "option", "HTML option"),
        new("textarea", "textarea", "HTML textarea"),
        new("ul", "ul", "HTML unordered list"),
        new("ol", "ol", "HTML ordered list"),
        new("li", "li", "HTML list item"),
        new("table", "table", "HTML table"),
        new("thead", "thead", "HTML table header"),
        new("tbody", "tbody", "HTML table body"),
        new("tr", "tr", "HTML table row"),
        new("th", "th", "HTML header cell"),
        new("td", "td", "HTML data cell"),
        new("section", "section", "HTML section"),
        new("article", "article", "HTML article"),
        new("header", "header", "HTML header"),
        new("footer", "footer", "HTML footer"),
        new("nav", "nav", "HTML navigation"),
        new("main", "main", "HTML main"),
        new("img", "img", "HTML image"),
        new("style", "style", "Embedded CSS"),
        new("script", "script", "Embedded script"),
        // Blazor components
        new("PageTitle", "PageTitle", "Blazor component"),
        new("NavLink", "NavLink", "Blazor component"),
        new("EditForm", "EditForm", "Blazor form component"),
        new("InputText", "InputText", "Blazor input component"),
        new("InputNumber", "InputNumber", "Blazor input component"),
        new("InputCheckbox", "InputCheckbox", "Blazor input component"),
        new("InputSelect", "InputSelect", "Blazor input component"),
        new("InputDate", "InputDate", "Blazor input component"),
        new("ValidationSummary", "ValidationSummary", "Blazor validation component"),
        new("ValidationMessage", "ValidationMessage", "Blazor validation component"),
        new("AuthorizeView", "AuthorizeView", "Blazor auth component"),
        new("CascadingValue", "CascadingValue", "Blazor cascading parameter"),
        new("ErrorBoundary", "ErrorBoundary", "Blazor error boundary"),
        new("HeadOutlet", "HeadOutlet", "Blazor head outlet"),
        new("Router", "Router", "Blazor router"),
        new("RouteView", "RouteView", "Blazor route view"),
        new("LayoutView", "LayoutView", "Blazor layout view")
    ];

    private static readonly CompletionItem[] MarkupAttributes =
    [
        new("class", "class=\"\"", "HTML attribute"),
        new("id", "id=\"\"", "HTML attribute"),
        new("style", "style=\"\"", "HTML attribute"),
        new("href", "href=\"\"", "HTML attribute"),
        new("src", "src=\"\"", "HTML attribute"),
        new("alt", "alt=\"\"", "HTML attribute"),
        new("type", "type=\"\"", "HTML attribute"),
        new("value", "value=\"\"", "HTML attribute"),
        new("name", "name=\"\"", "HTML attribute"),
        new("placeholder", "placeholder=\"\"", "HTML attribute"),
        new("disabled", "disabled", "HTML boolean attribute"),
        new("checked", "checked", "HTML boolean attribute"),
        new("title", "title=\"\"", "HTML attribute"),
        new("role", "role=\"\"", "ARIA attribute"),
        new("tabindex", "tabindex=\"\"", "HTML attribute"),
        // Razor / Blazor attributes
        new("@onclick", "@onclick=\"\"", "Blazor event handler"),
        new("@onchange", "@onchange=\"\"", "Blazor event handler"),
        new("@oninput", "@oninput=\"\"", "Blazor event handler"),
        new("@onkeydown", "@onkeydown=\"\"", "Blazor event handler"),
        new("@onsubmit", "@onsubmit=\"\"", "Blazor event handler"),
        new("@bind", "@bind=\"\"", "Blazor two-way binding"),
        new("@bind-Value", "@bind-Value=\"\"", "Blazor form binding"),
        new("@bind-Value:event", "@bind-Value:event=\"oninput\"", "Blazor binding event"),
        new("@ref", "@ref=\"\"", "Blazor element reference"),
        new("@key", "@key=\"\"", "Blazor diffing key"),
        new("@rendermode", "@rendermode=\"\"", "Blazor render mode"),
        new("@attributes", "@attributes=\"\"", "Blazor attribute splatting"),
        // MVC Tag Helper attributes
        new("asp-controller", "asp-controller=\"\"", "MVC tag helper"),
        new("asp-action", "asp-action=\"\"", "MVC tag helper"),
        new("asp-page", "asp-page=\"\"", "Razor Pages tag helper"),
        new("asp-for", "asp-for=\"\"", "MVC tag helper")
    ];

    public RazorCompletionProvider(
        CSharpCompletionProvider? csharpCompletionProvider = null,
        CSharpWorkspaceService? workspaceService = null)
    {
        _csharpCompletionProvider = csharpCompletionProvider;
        _workspaceService = workspaceService;
    }

    public async Task<IReadOnlyList<CompletionItem>> GetCompletionsAsync(
        IDocument document,
        int position,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        var text = document.GetText();
        var pos = Math.Clamp(position, 0, text.Length);

        // 1. Inside a @code { ... }, @functions { ... }, or @{ ... } block -> delegate to C# completion.
        if (RazorCodeBlockHelper.TryFindEnclosingCodeBlock(text, pos, out var block))
        {
            if (_csharpCompletionProvider is not null)
            {
                var slice = text.Substring(block.InnerStart, block.InnerEnd - block.InnerStart);
                var preamble = RazorCodeBlockHelper.BuildUsingPreamble(text, document.FilePath);
                var wrapped = RazorCodeBlockHelper.BuildWrappedBlock(block, slice, preamble, out var innerOffset, text, document.FilePath);
                var virtualPos = innerOffset + (pos - block.InnerStart);
                var virtualDoc = new SliceDocument(
                    $"razor-completion:{document.Id}:{block.InnerStart}",
                    document.FilePath,
                    wrapped,
                    document.Version);
                return await _csharpCompletionProvider
                    .GetCompletionsAsync(virtualDoc, virtualPos, cancellationToken)
                    .ConfigureAwait(false);
            }

            return [];
        }

        // 2. Inside an opening HTML/Blazor tag -> attributes or tag names + project/library/framework components.
        if (IsInsideOpeningTag(text, pos, out var afterTagName))
        {
            var prefix = ExtractPrefix(text, pos, includeAt: true);
            if (afterTagName)
            {
                return FilterByPrefix(MarkupAttributes, prefix);
            }

            var dynamicComponents = _workspaceService is not null
                ? await _workspaceService.GetRazorComponentsAsync(cancellationToken).ConfigureAwait(false)
                : [];

            if (dynamicComponents.Count == 0)
            {
                return FilterByPrefix(HtmlAndBlazorTags, prefix);
            }

            var merged = new List<CompletionItem>(dynamicComponents.Count + HtmlAndBlazorTags.Length);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in dynamicComponents)
            {
                if (seen.Add(item.Label))
                {
                    merged.Add(item);
                }
            }

            foreach (var item in HtmlAndBlazorTags)
            {
                if (seen.Add(item.Label))
                {
                    merged.Add(item);
                }
            }

            return merged
                .Where(item => string.IsNullOrEmpty(prefix) || item.Label.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                .OrderBy(item => item.Label, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        // 3. After '@' -> Razor directives & control flow keywords.
        var atPrefix = ExtractPrefix(text, pos, includeAt: true);
        if (atPrefix.StartsWith('@'))
        {
            return FilterByPrefix(RazorDirectives, atPrefix);
        }

        return [];
    }

    private static IReadOnlyList<CompletionItem> FilterByPrefix(CompletionItem[] items, string prefix)
    {
        if (string.IsNullOrEmpty(prefix))
        {
            return items;
        }

        return items
            .Where(item => item.Label.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    private static string ExtractPrefix(string text, int pos, bool includeAt)
    {
        var start = pos;
        while (start > 0)
        {
            var ch = text[start - 1];
            if (char.IsLetterOrDigit(ch) || ch is '_' or '-' or ':')
            {
                start--;
            }
            else if (includeAt && ch == '@')
            {
                start--;
                break;
            }
            else
            {
                break;
            }
        }

        return text.Substring(start, pos - start);
    }

    private static bool IsInsideOpeningTag(string text, int pos, out bool afterTagName)
    {
        afterTagName = false;
        var lastLt = -1;
        var lastGt = -1;
        for (var i = pos - 1; i >= 0; i--)
        {
            if (text[i] == '>')
            {
                lastGt = i;
                break;
            }

            if (text[i] == '<')
            {
                lastLt = i;
                break;
            }
        }

        if (lastLt < 0 || lastLt < lastGt)
        {
            return false;
        }

        // Closing tag `</...` is not an opening tag for attribute/tag completion.
        if (lastLt + 1 < text.Length && text[lastLt + 1] == '/')
        {
            return false;
        }

        // If there is whitespace between `<tag` and `pos`, we're in the attribute position.
        for (var i = lastLt + 1; i < pos; i++)
        {
            if (char.IsWhiteSpace(text[i]))
            {
                afterTagName = true;
                break;
            }
        }

        return true;
    }

    private sealed class SliceDocument(string id, string filePath, string text, int version) : IDocument
    {
        public string Id => id;
        public string FilePath => filePath;
        public string LanguageId => "csharp";
        public int Version => version;
        public string GetText() => text;
    }
}
