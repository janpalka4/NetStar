# Format Detection, Layered Highlighting, and Format Plugins

NetStar resolves a document's format by its **actual content and identity** rather than relying strictly on file extensions. This allows formats like `.csproj`, `.axaml`, or extensionless XML/JSON files to receive base format highlighting and lets specialized plugins (such as a future C# MSBuild provider) extend them via a layered highlight chain.

## Format Detection (`FileFormatDetector`)

Located in `src/NetStar.Core/Editor/FileFormatDetector.cs`, detection runs in order:

1. **Exact file names** (case-insensitive): well-known dotfiles such as `.gitignore`, `.gitattributes`, `.gitmodules`, `.gitconfig`, `.mailmap`, `COMMIT_EDITMSG`.
2. **Content signatures**:
   - Shebang lines (`#!` → `python`, `javascript`, `shell`).
   - Markup (`<!doctype html`, `<html`, `<head`, `<body` → `html`; `<?xml`, `<!DOCTYPE ...>`, XML root elements such as `<Project`, `<Window`, `<svg` → `xml`).
   - JSON objects/arrays (`{` / `[` with valid JSON token starts → `json`).
3. **File extension fallback** when content is empty or ambiguous.

## Layered Language Providers (`NetStar.Sdk` & `LanguageProviderRegistry`)

`ILanguageProvider` adds optional, backwards-compatible properties:

- `FileNames`: exact file names handled by the provider (e.g. `.gitignore`).
- `Priority`: higher priority wins when multiple providers match the same file or format.
- `BaseLanguageId`: optional base format ID (e.g. `"xml"` or `"css"`) whose syntax highlighter runs as Layer 0 before this provider's highlights are merged on top.
- `CanHandleDocument(string filePath, string? contentSample)`: optional content-based override (`true` = handle, `false` = reject, `null` = fall back to standard matching).
- `PreviewProvider`: optional `IDocumentPreviewProvider` producing a structured `DocumentPreview` (`PreviewHeading`, `PreviewParagraph`, `PreviewCodeBlock`, `PreviewListItem`, `PreviewBlockQuote`, `PreviewHorizontalRule`, `PreviewTable`).

`LanguageProviderRegistry.GetForDocument(document)` resolves the highest-priority provider, and `GetHighlightChain(provider)` returns the ordered list of providers from base format up to the specialized override (cycle-safe). `DocumentHighlighter` merges each layer using `HighlightSpanMerger.Merge`.

For example:
- `NetStar.Plugin.Xml` highlights `.csproj`, `.props`, `.targets`, `.axaml`, `.xaml`, and content-sniffed XML as `"xml"`. A specialized C# / MSBuild provider can register with `BaseLanguageId = "xml"` and a higher `Priority` to extend XML highlighting without replacing it.
- `NetStar.Plugin.Scss` sets `BaseLanguageId = "css"` so it inherits CSS highlighting and layers SCSS variables, `//` comments, directives, and `&` selectors on top.

## Theme Tokens

New semantic tokens added to both `BuiltInThemes.Dark` and `BuiltInThemes.Light`:

- `syntax.tag`
- `syntax.attribute`
- `syntax.property`
- `syntax.operator`
- `syntax.punctuation`
- `syntax.rainbow0` … `syntax.rainbow6` (used for rainbow row coloring in CSV/TSV)

## Built-in Format Plugins

Each plugin lives under `plugins/`, references **only** `NetStar.Sdk`, includes a `manifest.json`, and is copied into `plugins/<ProjectName>/` by `NetStar.Desktop.csproj`:

| Plugin | Language ID | Highlights / Features |
|---|---|---|
| `NetStar.Plugin.Xml` | `xml` | Tags, attributes, strings, comments, CDATA, PIs, entities; handles `.csproj`/`.props`/`.targets`/`.xaml`/`.axaml`/`.svg` and XML content sniffing |
| `NetStar.Plugin.Json` | `json` | Object keys, strings, numbers, booleans/`null`, punctuation, JSONC comments |
| `NetStar.Plugin.Yaml` | `yaml` | Keys, strings, numbers, booleans/`null`, anchors/aliases, tags, comments, markers |
| `NetStar.Plugin.Html` | `html` | `<!DOCTYPE>`, tags, attributes, strings, comments, entities |
| `NetStar.Plugin.Css` | `css` | Comments, at-rules, selectors, hex colors, properties, strings, numbers with units |
| `NetStar.Plugin.Scss` | `scss` | Extends `css` (`BaseLanguageId = "css"`) with `//` comments, `$variables`, directives, `#{...}`, `&`, `!default`/`!important` |
| `NetStar.Plugin.Markdown` | `markdown` | Syntax highlighting plus live theme-aware **Preview** (`MarkdownPreviewProvider` + `DocumentPreviewControl` toggle in editor tab bar) |
| `NetStar.Plugin.Csv` | `csv` | Rainbow row coloring across `syntax.rainbow0`…`syntax.rainbow6` for `.csv` and `.tsv` |
| `NetStar.Plugin.GitUtils` | `gitutils` | `.gitignore`, `.gitattributes`, `.gitmodules`, `.gitconfig`, `.mailmap`, `COMMIT_EDITMSG` |

## Tests

Covered by `tests/NetStar.Tests/FormatPluginsTests.cs`.
