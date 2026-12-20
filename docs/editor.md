# Custom Text Editor and Minimap

NetStar uses a **custom text editor written from scratch** without depending on AvaloniaEdit. The core editor displays plain text, is optimized for large files, and provides extension points for plugins (syntax highlighting, auto-completion, hover tips, and diagnostics with minimap markers).

---

## 1. Architecture

| Layer | Files | Responsibility |
| --- | --- | --- |
| `NetStar.Sdk` | `IDocument.cs`, `ILanguageProvider.cs` | Contracts for documents, `HighlightSpan`, `ISemanticHighlightProvider`, `ICompletionProvider`, `IDiagnosticProvider`, `ISignatureHelpProvider`, `IHoverProvider`, `IInlayHintProvider`, and `ICodeActionProvider`. |
| `NetStar.Core` | `Editor/PieceTable.cs`, `Editor/TextDocument.cs`, `Editor/LanguageProviderRegistry.cs` | **Piece Table** text buffer, document model with monotonically increasing version and undo/redo, async file loading/saving, and language provider registry. |
| `NetStar.Core` | `Settings/UiSettingsService.cs` | Persistent editor font settings (`EditorFontFamily`, `EditorFontSize`) with the `EditorFontChanged` event. |
| `NetStar.Avalonia` | `Controls/Editor/CodeEditorControl.cs` | Custom virtualized renderer using `DrawingContext` (draws visible lines only). |
| `NetStar.Avalonia` | `Controls/Editor/MinimapControl.cs` | Zoomed-out scrollbar (minimap) with sampling for large files and line markers for info/warning/error diagnostics. |
| `NetStar.Avalonia` | `Controls/Editor/EditorHostControl.axaml(.cs)` | Open document tabs, wiring between the editor and minimap, and empty-state display. |

---

## 2. Large File Optimizations

- **`PieceTable`**: The original file content remains immutable; all edits are appended to an append-only `StringBuilder` buffer and composed via a list of `Piece` slices.
- **Line Index**: Line start offsets are indexed for `O(log N)` lookup (`GetLineFromOffset`), and `GetLine(lineIndex)` returns only the requested line without materializing the entire document. Supports `LF`, `CRLF`, and `CR` line endings.
- **Virtualized Rendering**: `CodeEditorControl.Render` draws only lines in `FirstVisibleLine..LastVisibleLine`.
- **Minimap Sampling**: `MinimapControl` adapts rendering density to the control height so files with hundreds of thousands of lines render in constant time.

---

## 3. Plugin Extension Points

The core editor stays language-agnostic while providing full extension layers for plugins:

- **Syntax Highlighting**: `CodeEditorControl.SetHighlightSpans(int documentVersion, IReadOnlyList<HighlightSpan>? spans)` overrides text colors using `Token.*` resources from the active theme. Two-layer orchestration (Layer 0: `ISyntaxHighlightProvider`, Layer 1: async `ISemanticHighlightProvider` with debounce and `CancellationToken`) is handled by `DocumentHighlighter` and `HighlightSpanMerger`. See [csharp-highlighting.md](csharp-highlighting.md) for C# / Roslyn details.
- **Diagnostics (errors / warnings / info)**: `CodeEditorControl.SetDiagnostics(int documentVersion, IReadOnlyList<DiagnosticItem>? diagnostics)` draws wavy squiggles for errors/warnings and dotted underlines for info messages, displays hover tooltips with `Id: Message`, and forwards line markers to `MinimapControl.SetLineMarkers(...)` (`Token.Diagnostic.Error`, `Token.Diagnostic.Warning`, `Token.Diagnostic.Info`).
- **Auto-completion**: `CodeEditorControl.SetCompletionItems(IReadOnlyList<CompletionItem>? items)` and `HideCompletion()` render a floating popup at the caret styled with shadcn theme tokens.
- **Hover Tips**: `IHoverProvider` in `NetStar.Sdk` plus `CodeEditorControl.ShowHoverTip(string? text, Point position)` / `HideHoverTip()`.

Plugins register language providers via `IPluginContext.RegisterLanguageProvider(...)` into `LanguageProviderRegistry`.

---

## 4. Font Customization

In **Editor → Preferences** (`CustomizationPanel`), the **EDITOR — FONT** section provides:

- font family selection (preferred monospace fonts plus installed system fonts),
- font size in the range `8–32 pt`,
- reset button restoring defaults (`JetBrains Mono`, `13 pt`).

Changes apply immediately without restart (recomputing line and character metrics in `CodeEditorControl`) and persist in `ui-settings.json`.

---

## 5. Docking Individual Documents

When multiple documents are open, any document can be moved into its own dock zone (`Left`, `Right`, `Bottom`, or `Floating`):

- Right-click the document tab or click the `⋮` button in `EditorHostControl`, then choose **Dock Left**, **Dock Right**, **Dock Bottom**, or **Float Window**.
- The document becomes a dynamic panel prefixed with `doc:` (`DockLayoutService.DocumentPanelPrefix`), keeping its `TextDocument` and minimap, and can be moved freely between dock leaves or split recursively.
- Use the `⋯` / context menu to **Return to Editor**, or close it with `×`. Dynamic `doc:` panels are not persisted to `dock-layout.json`.
