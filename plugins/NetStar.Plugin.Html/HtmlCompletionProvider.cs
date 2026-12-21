using System.Text.RegularExpressions;
using NetStar.Sdk;

namespace NetStar.Plugin.Html;

/// <summary>
/// Context-aware HTML5 completion provider supporting tags (including smart closing tags <c>&lt;/...&gt;</c>),
/// void elements, global/ARIA/event/tag-specific attributes, and attribute value enumerations.
/// </summary>
public sealed partial class HtmlCompletionProvider : ICompletionProvider
{
    [GeneratedRegex(@"<(/?)([a-zA-Z][a-zA-Z0-9-]*)\b[^>]*?(/?)>", RegexOptions.Compiled)]
    private static partial Regex TagScanRegex();

    [GeneratedRegex(@"\s([a-zA-Z_:][a-zA-Z0-9_.:-]*)\s*=", RegexOptions.Compiled)]
    private static partial Regex AttrNameRegex();

    private static readonly HashSet<string> VoidElements = new(StringComparer.OrdinalIgnoreCase)
    {
        "area", "base", "br", "col", "embed", "hr", "img", "input",
        "link", "meta", "param", "source", "track", "wbr"
    };

    private static readonly string[] HtmlTags =
    [
        "!DOCTYPE", "a", "abbr", "address", "area", "article", "aside", "audio",
        "b", "base", "bdi", "bdo", "blockquote", "body", "br", "button",
        "canvas", "caption", "cite", "code", "col", "colgroup",
        "data", "datalist", "dd", "del", "details", "dfn", "dialog", "div", "dl", "dt",
        "em", "embed", "fieldset", "figcaption", "figure", "footer", "form",
        "h1", "h2", "h3", "h4", "h5", "h6", "head", "header", "hgroup", "hr", "html",
        "i", "iframe", "img", "input", "ins", "kbd", "label", "legend", "li", "link",
        "main", "map", "mark", "menu", "meta", "meter", "nav", "noscript",
        "object", "ol", "optgroup", "option", "output", "p", "picture", "pre", "progress",
        "q", "rp", "rt", "ruby", "s", "samp", "script", "search", "section", "select",
        "slot", "small", "source", "span", "strong", "style", "sub", "summary", "sup", "svg",
        "table", "tbody", "td", "template", "textarea", "tfoot", "th", "thead", "time",
        "title", "tr", "track", "u", "ul", "var", "video", "wbr"
    ];

    private static readonly string[] GlobalAttributes =
    [
        "accesskey", "autocapitalize", "autofocus", "class", "contenteditable",
        "data-", "dir", "draggable", "enterkeyhint", "hidden", "id", "inert",
        "inputmode", "is", "itemid", "itemprop", "itemref", "itemscope", "itemtype",
        "lang", "nonce", "part", "popover", "role", "slot", "spellcheck", "style",
        "tabindex", "title", "translate",
        "aria-label", "aria-labelledby", "aria-describedby", "aria-hidden",
        "aria-expanded", "aria-controls", "aria-selected", "aria-checked",
        "aria-disabled", "aria-pressed", "aria-live", "aria-modal", "aria-current",
        "aria-haspopup", "aria-invalid", "aria-required",
        "onclick", "onchange", "oninput", "onsubmit", "onkeydown", "onkeyup",
        "onfocus", "onblur", "onmouseenter", "onmouseleave", "onload", "onerror"
    ];

    private static readonly Dictionary<string, string[]> TagAttributes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["a"] = ["href", "target", "rel", "download", "hreflang", "type", "referrerpolicy"],
        ["img"] = ["src", "alt", "width", "height", "loading", "decoding", "srcset", "sizes", "crossorigin", "referrerpolicy", "fetchpriority"],
        ["input"] = ["type", "name", "value", "placeholder", "checked", "disabled", "readonly", "required", "autocomplete", "autofocus", "min", "max", "step", "minlength", "maxlength", "pattern", "multiple", "accept", "list", "form", "size"],
        ["button"] = ["type", "name", "value", "disabled", "form", "formaction", "formenctype", "formmethod", "formnovalidate", "formtarget", "popovertarget", "popovertargetaction"],
        ["form"] = ["action", "method", "enctype", "target", "novalidate", "autocomplete", "name", "accept-charset"],
        ["label"] = ["for", "form"],
        ["select"] = ["name", "multiple", "size", "disabled", "required", "autocomplete", "form"],
        ["option"] = ["value", "selected", "disabled", "label"],
        ["textarea"] = ["name", "rows", "cols", "placeholder", "disabled", "readonly", "required", "minlength", "maxlength", "wrap", "autocomplete", "form"],
        ["link"] = ["rel", "href", "type", "media", "crossorigin", "integrity", "as", "sizes", "referrerpolicy", "disabled"],
        ["script"] = ["src", "type", "async", "defer", "crossorigin", "integrity", "nomodule", "referrerpolicy", "fetchpriority"],
        ["meta"] = ["charset", "name", "content", "http-equiv", "property"],
        ["iframe"] = ["src", "srcdoc", "name", "width", "height", "sandbox", "allow", "allowfullscreen", "loading", "referrerpolicy"],
        ["video"] = ["src", "poster", "width", "height", "controls", "autoplay", "loop", "muted", "preload", "playsinline", "crossorigin"],
        ["audio"] = ["src", "controls", "autoplay", "loop", "muted", "preload", "crossorigin"],
        ["source"] = ["src", "srcset", "type", "media", "sizes", "width", "height"],
        ["td"] = ["colspan", "rowspan", "headers"],
        ["th"] = ["colspan", "rowspan", "scope", "abbr", "headers"],
        ["ol"] = ["start", "reversed", "type"],
        ["li"] = ["value"],
        ["canvas"] = ["width", "height"],
        ["dialog"] = ["open"],
        ["details"] = ["open", "name"],
        ["time"] = ["datetime"],
        ["progress"] = ["value", "max"],
        ["meter"] = ["value", "min", "max", "low", "high", "optimum"],
        ["html"] = ["lang", "dir", "xmlns"],
        ["svg"] = ["xmlns", "viewBox", "width", "height", "fill", "stroke", "stroke-width"]
    };

    private static readonly Dictionary<string, string[]> AttributeValues = new(StringComparer.OrdinalIgnoreCase)
    {
        ["type"] = ["text", "password", "email", "number", "tel", "url", "search", "date", "datetime-local", "time", "month", "week", "color", "checkbox", "radio", "range", "file", "hidden", "submit", "reset", "button", "module", "text/javascript", "text/css"],
        ["rel"] = ["stylesheet", "icon", "preload", "prefetch", "preconnect", "canonical", "noopener", "noreferrer", "nofollow", "alternate", "manifest"],
        ["target"] = ["_blank", "_self", "_parent", "_top"],
        ["method"] = ["get", "post", "dialog"],
        ["enctype"] = ["application/x-www-form-urlencoded", "multipart/form-data", "text/plain"],
        ["loading"] = ["lazy", "eager"],
        ["decoding"] = ["async", "sync", "auto"],
        ["fetchpriority"] = ["high", "low", "auto"],
        ["crossorigin"] = ["anonymous", "use-credentials"],
        ["referrerpolicy"] = ["no-referrer", "no-referrer-when-downgrade", "origin", "origin-when-cross-origin", "same-origin", "strict-origin", "strict-origin-when-cross-origin", "unsafe-url"],
        ["autocomplete"] = ["on", "off", "name", "email", "username", "current-password", "new-password", "tel", "url", "street-address", "postal-code", "country"],
        ["dir"] = ["ltr", "rtl", "auto"],
        ["inputmode"] = ["none", "text", "decimal", "numeric", "tel", "search", "email", "url"],
        ["wrap"] = ["soft", "hard"],
        ["preload"] = ["none", "metadata", "auto"],
        ["as"] = ["script", "style", "font", "image", "fetch", "audio", "video", "document"],
        ["scope"] = ["row", "col", "rowgroup", "colgroup"],
        ["role"] = ["button", "link", "dialog", "alert", "alertdialog", "menu", "menuitem", "navigation", "main", "banner", "contentinfo", "complementary", "region", "search", "tab", "tablist", "tabpanel", "listbox", "option", "checkbox", "radio", "switch", "progressbar", "status", "tooltip", "img"],
        ["aria-live"] = ["off", "polite", "assertive"],
        ["aria-hidden"] = ["true", "false"],
        ["aria-expanded"] = ["true", "false"],
        ["aria-selected"] = ["true", "false"],
        ["aria-checked"] = ["true", "false", "mixed"],
        ["aria-disabled"] = ["true", "false"],
        ["aria-modal"] = ["true", "false"],
        ["contenteditable"] = ["true", "false", "plaintext-only"],
        ["draggable"] = ["true", "false"],
        ["spellcheck"] = ["true", "false"],
        ["translate"] = ["yes", "no"],
        ["popover"] = ["auto", "manual"],
        ["http-equiv"] = ["Content-Security-Policy", "content-type", "refresh", "X-UA-Compatible"]
    };

    public Task<IReadOnlyList<CompletionItem>> GetCompletionsAsync(
        IDocument document,
        int position,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        cancellationToken.ThrowIfCancellationRequested();

        var text = document.GetText();
        position = Math.Clamp(position, 0, text.Length);

        var lastLt = text.LastIndexOf('<', position - 1 >= 0 ? position - 1 : 0);
        var lastGt = text.LastIndexOf('>', position - 1 >= 0 ? position - 1 : 0);
        if (lastLt < 0 || lastGt > lastLt)
        {
            return Task.FromResult<IReadOnlyList<CompletionItem>>([]);
        }

        var insideTag = text[(lastLt + 1)..position];

        // 1. Closing tag: </...
        if (insideTag.StartsWith('/'))
        {
            var prefix = insideTag[1..].Trim();
            var items = new List<CompletionItem>();
            var openStack = ComputeOpenTagStack(text[..lastLt]);
            for (var i = openStack.Count - 1; i >= 0; i--)
            {
                var tag = openStack[i];
                items.Add(new CompletionItem(tag, tag + ">", i == openStack.Count - 1 ? "Close current tag" : "Close open tag"));
            }

            return Task.FromResult(FilterAndDedupe(items, prefix, preserveOrder: true));
        }

        // 2. Tag name context: <div (no whitespace yet)
        if (!insideTag.Any(char.IsWhiteSpace))
        {
            var items = new List<CompletionItem>();
            foreach (var tag in HtmlTags)
            {
                if (tag == "!DOCTYPE")
                {
                    items.Add(new CompletionItem("!DOCTYPE html", "!DOCTYPE html>", "HTML5 doctype"));
                }
                else
                {
                    var isVoid = VoidElements.Contains(tag);
                    items.Add(new CompletionItem(tag, tag, isVoid ? "HTML void element" : "HTML element"));
                }
            }

            return Task.FromResult(FilterAndDedupe(items, insideTag));
        }

        // 3. Inside attribute value: attr="..." or attr='...'
        var activeAttr = TryGetActiveAttributeValueContext(insideTag, out var valPrefix);
        if (activeAttr is not null)
        {
            var items = new List<CompletionItem>();
            if (AttributeValues.TryGetValue(activeAttr, out var values))
            {
                foreach (var v in values)
                {
                    items.Add(new CompletionItem(v, v, $"{activeAttr} value"));
                }
            }

            return Task.FromResult(FilterAndDedupe(items, valPrefix));
        }

        // 4. Attribute name context
        var wsIdx = 0;
        while (wsIdx < insideTag.Length && !char.IsWhiteSpace(insideTag[wsIdx]))
        {
            wsIdx++;
        }

        var tagName = insideTag[..wsIdx];
        var existingAttrs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in AttrNameRegex().Matches(insideTag))
        {
            existingAttrs.Add(m.Groups[1].Value);
        }

        var attrPrefix = ExtractAttrPrefix(insideTag);
        var attrItems = new List<CompletionItem>();

        if (TagAttributes.TryGetValue(tagName, out var specific))
        {
            foreach (var attr in specific)
            {
                if (!existingAttrs.Contains(attr))
                {
                    attrItems.Add(new CompletionItem(attr, $"{attr}=\"\"", $"<{tagName}> attribute"));
                }
            }
        }

        foreach (var attr in GlobalAttributes)
        {
            if (!existingAttrs.Contains(attr))
            {
                var insert = attr.EndsWith('-') ? attr : $"{attr}=\"\"";
                attrItems.Add(new CompletionItem(attr, insert, "Global HTML attribute"));
            }
        }

        return Task.FromResult(FilterAndDedupe(attrItems, attrPrefix));
    }

    private static List<string> ComputeOpenTagStack(string beforeClosingTag)
    {
        var stack = new List<string>();
        foreach (Match m in TagScanRegex().Matches(beforeClosingTag))
        {
            var isClosing = m.Groups[1].Value == "/";
            var name = m.Groups[2].Value;
            var isSelfClosing = m.Groups[3].Value == "/";
            if (isSelfClosing || VoidElements.Contains(name))
            {
                continue;
            }

            if (isClosing)
            {
                for (var i = stack.Count - 1; i >= 0; i--)
                {
                    if (string.Equals(stack[i], name, StringComparison.OrdinalIgnoreCase))
                    {
                        stack.RemoveRange(i, stack.Count - i);
                        break;
                    }
                }
            }
            else
            {
                stack.Add(name);
            }
        }

        return stack;
    }

    private static string? TryGetActiveAttributeValueContext(string insideTag, out string valuePrefix)
    {
        valuePrefix = string.Empty;
        char? quote = null;
        var quoteIndex = -1;

        for (var i = 0; i < insideTag.Length; i++)
        {
            var ch = insideTag[i];
            if (quote is null)
            {
                if (ch is '"' or '\'')
                {
                    quote = ch;
                    quoteIndex = i;
                }
            }
            else if (ch == quote)
            {
                quote = null;
                quoteIndex = -1;
            }
        }

        if (quote is null || quoteIndex < 0)
        {
            return null;
        }

        valuePrefix = insideTag[(quoteIndex + 1)..];
        var beforeQuote = insideTag[..quoteIndex].TrimEnd();
        if (!beforeQuote.EndsWith('='))
        {
            return null;
        }

        var beforeEq = beforeQuote[..^1].TrimEnd();
        var start = beforeEq.Length;
        while (start > 0 && (char.IsLetterOrDigit(beforeEq[start - 1]) || beforeEq[start - 1] is '-' or '_' or ':'))
        {
            start--;
        }

        return start < beforeEq.Length ? beforeEq[start..] : null;
    }

    private static string ExtractAttrPrefix(string insideTag)
    {
        var start = insideTag.Length;
        while (start > 0 && (char.IsLetterOrDigit(insideTag[start - 1]) || insideTag[start - 1] is '-' or '_' or ':'))
        {
            start--;
        }

        return insideTag[start..];
    }

    private static IReadOnlyList<CompletionItem> FilterAndDedupe(List<CompletionItem> items, string prefix, bool preserveOrder = false)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<CompletionItem>(items.Count);

        foreach (var item in items)
        {
            if (!seen.Add(item.Label))
            {
                continue;
            }

            if (prefix.Length == 0 || item.Label.Contains(prefix, StringComparison.OrdinalIgnoreCase))
            {
                result.Add(item);
            }
        }

        if (!preserveOrder)
        {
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
        }

        return result;
    }
}
