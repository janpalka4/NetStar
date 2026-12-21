using System.Text.RegularExpressions;
using NetStar.Sdk;

namespace NetStar.Plugin.Css;

/// <summary>
/// Context-aware CSS completion provider supporting properties, property-specific values,
/// colors, global keywords, at-rules, pseudo-classes/elements, custom CSS variables (<c>var(--*)</c>),
/// and document selectors (classes, IDs, HTML tags).
/// </summary>
public sealed partial class CssCompletionProvider : ICompletionProvider
{
    [GeneratedRegex(@"--[a-zA-Z0-9_-]+", RegexOptions.Compiled)]
    private static partial Regex CustomVarRegex();

    [GeneratedRegex(@"\.([a-zA-Z_-][a-zA-Z0-9_-]*)", RegexOptions.Compiled)]
    private static partial Regex ClassSelectorRegex();

    [GeneratedRegex(@"#([a-zA-Z_-][a-zA-Z0-9_-]*)", RegexOptions.Compiled)]
    private static partial Regex IdSelectorRegex();

    private static readonly string[] AtRules =
    [
        "@charset", "@container", "@counter-style", "@font-face", "@import",
        "@keyframes", "@layer", "@media", "@namespace", "@page", "@property",
        "@scope", "@starting-style", "@supports"
    ];

    private static readonly string[] PseudoClasses =
    [
        ":active", ":checked", ":default", ":disabled", ":empty", ":enabled",
        ":first-child", ":first-of-type", ":focus", ":focus-visible", ":focus-within",
        ":has()", ":hover", ":in-range", ":indeterminate", ":invalid", ":is()",
        ":lang()", ":last-child", ":last-of-type", ":link", ":not()", ":nth-child()",
        ":nth-last-child()", ":nth-last-of-type()", ":nth-of-type()", ":only-child",
        ":only-of-type", ":optional", ":out-of-range", ":placeholder-shown",
        ":read-only", ":read-write", ":required", ":root", ":target", ":valid",
        ":visited", ":where()"
    ];

    private static readonly string[] PseudoElements =
    [
        "::after", "::backdrop", "::before", "::file-selector-button", "::first-letter",
        "::first-line", "::marker", "::part()", "::placeholder", "::selection", "::slotted()"
    ];

    private static readonly string[] Properties =
    [
        "accent-color", "align-content", "align-items", "align-self", "all",
        "animation", "animation-delay", "animation-direction", "animation-duration",
        "animation-fill-mode", "animation-iteration-count", "animation-name",
        "animation-play-state", "animation-timing-function", "appearance",
        "aspect-ratio", "backdrop-filter", "backface-visibility", "background",
        "background-attachment", "background-blend-mode", "background-clip",
        "background-color", "background-image", "background-origin",
        "background-position", "background-repeat", "background-size", "border",
        "border-bottom", "border-bottom-color", "border-bottom-left-radius",
        "border-bottom-right-radius", "border-bottom-style", "border-bottom-width",
        "border-collapse", "border-color", "border-left", "border-left-color",
        "border-left-style", "border-left-width", "border-radius", "border-right",
        "border-right-color", "border-right-style", "border-right-width",
        "border-spacing", "border-style", "border-top", "border-top-color",
        "border-top-left-radius", "border-top-right-radius", "border-top-style",
        "border-top-width", "border-width", "bottom", "box-shadow", "box-sizing",
        "caret-color", "clear", "clip-path", "color", "color-scheme", "column-gap",
        "columns", "container-name", "container-type", "content", "cursor",
        "direction", "display", "fill", "filter", "flex", "flex-basis",
        "flex-direction", "flex-flow", "flex-grow", "flex-shrink", "flex-wrap",
        "float", "font", "font-family", "font-feature-settings", "font-size",
        "font-stretch", "font-style", "font-variant", "font-weight", "gap", "grid",
        "grid-area", "grid-auto-columns", "grid-auto-flow", "grid-auto-rows",
        "grid-column", "grid-column-end", "grid-column-start", "grid-row",
        "grid-row-end", "grid-row-start", "grid-template", "grid-template-areas",
        "grid-template-columns", "grid-template-rows", "height", "inset",
        "isolation", "justify-content", "justify-items", "justify-self", "left",
        "letter-spacing", "line-height", "list-style", "list-style-position",
        "list-style-type", "margin", "margin-bottom", "margin-inline", "margin-left",
        "margin-right", "margin-top", "max-height", "max-width", "min-height",
        "min-width", "mix-blend-mode", "object-fit", "object-position", "opacity",
        "order", "outline", "outline-color", "outline-offset", "outline-style",
        "outline-width", "overflow", "overflow-wrap", "overflow-x", "overflow-y",
        "padding", "padding-block", "padding-bottom", "padding-inline", "padding-left",
        "padding-right", "padding-top", "perspective", "place-content", "place-items",
        "place-self", "pointer-events", "position", "resize", "right", "rotate",
        "row-gap", "scale", "scroll-behavior", "scroll-margin", "scroll-padding",
        "scroll-snap-align", "scroll-snap-type", "scrollbar-color", "scrollbar-width",
        "stroke", "stroke-dasharray", "stroke-linecap", "stroke-linejoin",
        "stroke-width", "tab-size", "table-layout", "text-align", "text-decoration",
        "text-decoration-color", "text-decoration-line", "text-decoration-style",
        "text-indent", "text-overflow", "text-shadow", "text-transform", "top",
        "transform", "transform-origin", "transition", "transition-delay",
        "transition-duration", "transition-property", "transition-timing-function",
        "translate", "unicode-bidi", "user-select", "vertical-align", "visibility",
        "white-space", "width", "will-change", "word-break", "word-spacing",
        "writing-mode", "z-index"
    ];

    private static readonly string[] GlobalKeywords =
    [
        "inherit", "initial", "unset", "revert", "revert-layer", "auto", "none",
        "var()", "calc()", "clamp()", "min()", "max()", "!important"
    ];

    private static readonly string[] NamedColors =
    [
        "transparent", "currentColor", "black", "white", "gray", "silver",
        "red", "green", "blue", "yellow", "orange", "purple", "pink", "cyan",
        "magenta", "teal", "navy", "indigo", "violet", "brown", "gold",
        "rebeccapurple", "crimson", "coral", "salmon", "tomato", "slategray",
        "rgb()", "rgba()", "hsl()", "hsla()", "oklch()", "color-mix()"
    ];

    private static readonly HashSet<string> ColorProperties = new(StringComparer.OrdinalIgnoreCase)
    {
        "color", "background", "background-color", "border-color",
        "border-top-color", "border-right-color", "border-bottom-color", "border-left-color",
        "outline-color", "caret-color", "accent-color", "fill", "stroke",
        "text-decoration-color", "scrollbar-color", "box-shadow", "text-shadow"
    };

    private static readonly Dictionary<string, string[]> PropertyValues = new(StringComparer.OrdinalIgnoreCase)
    {
        ["display"] = ["block", "inline", "inline-block", "flex", "inline-flex", "grid", "inline-grid", "table", "table-row", "table-cell", "contents", "flow-root", "list-item", "none"],
        ["position"] = ["static", "relative", "absolute", "fixed", "sticky"],
        ["flex-direction"] = ["row", "row-reverse", "column", "column-reverse"],
        ["flex-wrap"] = ["nowrap", "wrap", "wrap-reverse"],
        ["justify-content"] = ["flex-start", "flex-end", "center", "space-between", "space-around", "space-evenly", "start", "end", "stretch"],
        ["align-items"] = ["stretch", "flex-start", "flex-end", "center", "baseline", "start", "end"],
        ["align-content"] = ["stretch", "flex-start", "flex-end", "center", "space-between", "space-around", "space-evenly"],
        ["align-self"] = ["auto", "stretch", "flex-start", "flex-end", "center", "baseline"],
        ["justify-items"] = ["start", "end", "center", "stretch"],
        ["justify-self"] = ["auto", "start", "end", "center", "stretch"],
        ["place-items"] = ["center", "start", "end", "stretch", "baseline"],
        ["place-content"] = ["center", "start", "end", "stretch", "space-between", "space-around", "space-evenly"],
        ["grid-auto-flow"] = ["row", "column", "dense", "row dense", "column dense"],
        ["text-align"] = ["left", "right", "center", "justify", "start", "end"],
        ["text-decoration"] = ["none", "underline", "overline", "line-through"],
        ["text-decoration-line"] = ["none", "underline", "overline", "line-through"],
        ["text-decoration-style"] = ["solid", "double", "dotted", "dashed", "wavy"],
        ["text-transform"] = ["none", "uppercase", "lowercase", "capitalize"],
        ["text-overflow"] = ["clip", "ellipsis"],
        ["font-weight"] = ["100", "200", "300", "400", "500", "600", "700", "800", "900", "normal", "bold", "bolder", "lighter"],
        ["font-style"] = ["normal", "italic", "oblique"],
        ["overflow"] = ["visible", "hidden", "scroll", "auto", "clip"],
        ["overflow-x"] = ["visible", "hidden", "scroll", "auto", "clip"],
        ["overflow-y"] = ["visible", "hidden", "scroll", "auto", "clip"],
        ["overflow-wrap"] = ["normal", "break-word", "anywhere"],
        ["word-break"] = ["normal", "break-all", "keep-all", "break-word"],
        ["white-space"] = ["normal", "nowrap", "pre", "pre-wrap", "pre-line", "break-spaces"],
        ["visibility"] = ["visible", "hidden", "collapse"],
        ["pointer-events"] = ["auto", "none", "all"],
        ["cursor"] = ["auto", "default", "pointer", "text", "move", "not-allowed", "wait", "progress", "crosshair", "grab", "grabbing", "help", "col-resize", "row-resize", "ew-resize", "ns-resize"],
        ["box-sizing"] = ["content-box", "border-box"],
        ["border-style"] = ["none", "solid", "dashed", "dotted", "double", "groove", "ridge", "inset", "outset", "hidden"],
        ["outline-style"] = ["none", "solid", "dashed", "dotted", "double"],
        ["border-collapse"] = ["collapse", "separate"],
        ["background-repeat"] = ["repeat", "no-repeat", "repeat-x", "repeat-y", "space", "round"],
        ["background-size"] = ["auto", "cover", "contain"],
        ["background-position"] = ["center", "top", "bottom", "left", "right", "top left", "top right", "bottom left", "bottom right"],
        ["background-attachment"] = ["scroll", "fixed", "local"],
        ["object-fit"] = ["fill", "contain", "cover", "none", "scale-down"],
        ["user-select"] = ["auto", "none", "text", "all"],
        ["appearance"] = ["none", "auto"],
        ["list-style-type"] = ["none", "disc", "circle", "square", "decimal", "lower-alpha", "upper-alpha", "lower-roman", "upper-roman"],
        ["vertical-align"] = ["baseline", "sub", "super", "top", "text-top", "middle", "bottom", "text-bottom"],
        ["float"] = ["none", "left", "right", "inline-start", "inline-end"],
        ["clear"] = ["none", "left", "right", "both"],
        ["resize"] = ["none", "both", "horizontal", "vertical"],
        ["scroll-behavior"] = ["auto", "smooth"],
        ["table-layout"] = ["auto", "fixed"],
        ["color-scheme"] = ["light", "dark", "light dark", "normal"],
        ["animation-direction"] = ["normal", "reverse", "alternate", "alternate-reverse"],
        ["animation-fill-mode"] = ["none", "forwards", "backwards", "both"],
        ["animation-timing-function"] = ["ease", "linear", "ease-in", "ease-out", "ease-in-out", "step-start", "step-end", "cubic-bezier()"],
        ["transition-timing-function"] = ["ease", "linear", "ease-in", "ease-out", "ease-in-out", "cubic-bezier()"],
        ["scrollbar-width"] = ["auto", "thin", "none"],
        ["isolation"] = ["auto", "isolate"],
        ["mix-blend-mode"] = ["normal", "multiply", "screen", "overlay", "darken", "lighten", "color-dodge", "color-burn", "hard-light", "soft-light", "difference", "exclusion", "hue", "saturation", "color", "luminosity"]
    };

    private static readonly string[] HtmlTagSelectors =
    [
        "html", "body", "main", "header", "footer", "nav", "aside", "section", "article",
        "div", "span", "p", "h1", "h2", "h3", "h4", "h5", "h6", "a", "button", "input",
        "select", "textarea", "label", "form", "fieldset", "ul", "ol", "li", "dl", "dt", "dd",
        "table", "thead", "tbody", "tfoot", "tr", "th", "td", "img", "svg", "canvas",
        "video", "audio", "pre", "code", "blockquote", "hr", "br", "dialog", "details", "summary"
    ];

    public Task<IReadOnlyList<CompletionItem>> GetCompletionsAsync(
        IDocument document,
        int position,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        cancellationToken.ThrowIfCancellationRequested();

        var text = document.GetText();
        position = Math.Clamp(position, 0, text.Length);

        var items = new List<CompletionItem>();
        var prefix = ExtractPrefix(text, position, out var start);
        var beforeToken = text[..start];

        // 1. Inside var(--...)
        if (IsInsideVarCall(beforeToken, prefix))
        {
            foreach (Match m in CustomVarRegex().Matches(text))
            {
                items.Add(new CompletionItem(m.Value, m.Value, "CSS custom property"));
            }

            return Task.FromResult(FilterAndDedupe(items, prefix));
        }

        // 2. At-rule (@media, @keyframes, ...)
        if (prefix.StartsWith('@') || (start > 0 && text[start - 1] == '@'))
        {
            var atPrefix = prefix.StartsWith('@') ? prefix : "@" + prefix;
            foreach (var rule in AtRules)
            {
                items.Add(new CompletionItem(rule, rule, "CSS at-rule"));
            }

            return Task.FromResult(FilterAndDedupe(items, atPrefix));
        }

        // Determine if inside a declaration block { ... }
        var lastOpen = beforeToken.LastIndexOf('{');
        var lastClose = beforeToken.LastIndexOf('}');
        var insideBlock = lastOpen > lastClose;

        if (insideBlock)
        {
            var blockTail = beforeToken[(lastOpen + 1)..];
            var lastSemi = blockTail.LastIndexOf(';');
            var statement = lastSemi >= 0 ? blockTail[(lastSemi + 1)..] : blockTail;
            var colonIdx = statement.IndexOf(':');

            if (colonIdx >= 0)
            {
                // Property value context
                var propName = statement[..colonIdx].Trim();
                if (PropertyValues.TryGetValue(propName, out var values))
                {
                    foreach (var v in values)
                    {
                        items.Add(new CompletionItem(v, v, $"{propName} value"));
                    }
                }

                if (ColorProperties.Contains(propName))
                {
                    foreach (var color in NamedColors)
                    {
                        items.Add(new CompletionItem(color, color, "CSS color"));
                    }
                }

                foreach (Match m in CustomVarRegex().Matches(text))
                {
                    items.Add(new CompletionItem($"var({m.Value})", $"var({m.Value})", "CSS variable"));
                }

                foreach (var kw in GlobalKeywords)
                {
                    items.Add(new CompletionItem(kw, kw, "CSS keyword"));
                }

                return Task.FromResult(FilterAndDedupe(items, prefix));
            }

            // Property name context
            foreach (var prop in Properties)
            {
                items.Add(new CompletionItem(prop, prop + ": ", "CSS property"));
            }

            return Task.FromResult(FilterAndDedupe(items, prefix));
        }

        // 3. Selector context: pseudo-elements (::) or pseudo-classes (:)
        var doubleColonIdx = prefix.LastIndexOf("::", StringComparison.Ordinal);
        if (beforeToken.EndsWith("::", StringComparison.Ordinal) || doubleColonIdx >= 0)
        {
            var pfx = doubleColonIdx >= 0 ? prefix[doubleColonIdx..] : "::" + prefix;
            foreach (var pe in PseudoElements)
            {
                items.Add(new CompletionItem(pe, pe, "CSS pseudo-element"));
            }

            return Task.FromResult(FilterAndDedupe(items, pfx));
        }

        var singleColonIdx = prefix.LastIndexOf(':');
        if (beforeToken.EndsWith(':') || singleColonIdx >= 0)
        {
            var pfx = singleColonIdx >= 0 ? prefix[singleColonIdx..] : ":" + prefix;
            foreach (var pc in PseudoClasses)
            {
                items.Add(new CompletionItem(pc, pc, "CSS pseudo-class"));
            }

            return Task.FromResult(FilterAndDedupe(items, pfx));
        }

        // 4. Class / ID selector suggestions from current file
        if (beforeToken.EndsWith('.') || prefix.StartsWith('.'))
        {
            var pfx = prefix.TrimStart('.');
            foreach (Match m in ClassSelectorRegex().Matches(text))
            {
                items.Add(new CompletionItem("." + m.Groups[1].Value, m.Groups[1].Value, "Class selector"));
            }

            return Task.FromResult(FilterAndDedupe(items, pfx));
        }

        if (beforeToken.EndsWith('#') || prefix.StartsWith('#'))
        {
            var pfx = prefix.TrimStart('#');
            foreach (Match m in IdSelectorRegex().Matches(text))
            {
                items.Add(new CompletionItem("#" + m.Groups[1].Value, m.Groups[1].Value, "ID selector"));
            }

            return Task.FromResult(FilterAndDedupe(items, pfx));
        }

        // 5. HTML tag selectors
        foreach (var tag in HtmlTagSelectors)
        {
            items.Add(new CompletionItem(tag, tag, "HTML element selector"));
        }

        return Task.FromResult(FilterAndDedupe(items, prefix));
    }

    private static bool IsInsideVarCall(string beforeToken, string prefix)
    {
        var idx = beforeToken.LastIndexOf("var(", StringComparison.OrdinalIgnoreCase);
        if (idx < 0)
        {
            return false;
        }

        var tail = beforeToken[(idx + 4)..];
        return !tail.Contains(')') && (prefix.StartsWith("--", StringComparison.Ordinal) || tail.TrimStart().StartsWith("--", StringComparison.Ordinal) || tail.Trim().Length == 0);
    }

    private static string ExtractPrefix(string text, int position, out int start)
    {
        start = position;
        while (start > 0)
        {
            var ch = text[start - 1];
            if (char.IsLetterOrDigit(ch) || ch is '-' or '_' or '@' or '!' or '.' or '#' or ':')
            {
                start--;
            }
            else
            {
                break;
            }
        }

        return text[start..position];
    }

    private static IReadOnlyList<CompletionItem> FilterAndDedupe(List<CompletionItem> items, string prefix)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<CompletionItem>(items.Count);

        foreach (var item in items)
        {
            if (!seen.Add(item.Label))
            {
                continue;
            }

            if (prefix.Length == 0 ||
                item.Label.Contains(prefix, StringComparison.OrdinalIgnoreCase) ||
                (item.InsertText?.Contains(prefix, StringComparison.OrdinalIgnoreCase) ?? false))
            {
                result.Add(item);
            }
        }

        result.Sort((a, b) =>
        {
            var aStarts = prefix.Length > 0 && a.Label.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
            var bStarts = prefix.Length > 0 && b.Label.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
            if (aStarts != bStarts)
            {
                return aStarts ? -1 : 1;
            }

            return StringComparer.OrdinalIgnoreCase.Compare(a.Label, b.Label);
        });

        return result;
    }
}
