# Search Everywhere (`Ctrl+T`)

NetStar provides a Rider-style **Search Everywhere** dialog accessible via `Ctrl+T` or **Edit → Search Everywhere...**.

## Scopes

Press `Tab` / `Shift+Tab` (or click the scope tabs) to switch between:

- **All** — Searches files, symbols, and (for queries of 2+ characters) full-text matches together.
- **Files** — Fuzzy and CamelHumps matching across workspace file names and relative paths (for example, `sepc` matches `SqlExecutionPlanControl.cs`).
- **Symbols** — Fast declaration matching for types (`class`, `interface`, `struct`, `record`, `enum`), methods, and SQL objects (`TABLE`, `VIEW`, `PROCEDURE`, `FUNCTION`, `INDEX`).
- **Text** — Full-text line search across non-binary workspace files up to 2 MB.

## Ignored Paths

`WorkspaceSearchService` automatically skips common build/metadata folders (`.git`, `.vs`, `.vscode`, `.idea`, `bin`, `obj`, `node_modules`, `packages`, `cache`, `TestResults`) and binary extensions.

## Architecture

- **`NetStar.Core/Search/WorkspaceSearchService.cs`** — Async, cancellable search engine with CamelHumps scoring and lightweight declaration extraction.
- **`NetStar.Avalonia/Controls/SearchEverywhereDialog.cs`** — Theme-aware shadcn modal dialog with debounced search (`100 ms`), syntax-highlighted scrollable preview, keyboard navigation (`↑↓`, `Enter`, `Tab`, `Esc`), and direct navigation to file, line, and column.

---

## Find and Replace (`Ctrl+F` / `Ctrl+H`)

NetStar includes a Visual Studio-style floating **Find and Replace** overlay in the top-right corner of the active editor:

- **`Ctrl+F`** (or **Edit → Find...**) opens the Find panel pre-filled with the current selection.
- **`Ctrl+H`** (or **Edit → Replace...**) opens it with the Replace row expanded.
- **Scopes**: `Current File`, `Current Project` (nearest directory containing a `.csproj`/`.fsproj`/`.vbproj`), and `Solution`.
- **Toggleable options**:
  - **`Aa`** — Match Case
  - **`W`** — Match Whole Word
  - **`.*`** — Regular Expressions (supports `$1` capture-group substitution in Replace / Replace All)
- **Undo-safe editing**: Replacements in the active document go through `TextDocument.Replace`, preserving undo history and dirty state.

Implementation lives in **`NetStar.Core/Search/FindReplaceService.cs`** and **`NetStar.Avalonia/Controls/Editor/FindReplaceOverlay.cs`**.
