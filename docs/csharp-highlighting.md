# C# Syntax Highlighting, Diagnostics, and Roslyn Solution Analysis

The `NetStar.Plugin.CSharp` plugin provides two-layer syntax highlighting for `.cs` files, real-time diagnostics while typing, and asynchronous Roslyn solution analysis with disk caching—without introducing language-specific logic into the core (`NetStar.Core` or `NetStar.Avalonia`).

---

## 1. Contracts in `NetStar.Sdk`

- **`ISyntaxHighlightProvider`** (optional property `ILanguageProvider.SyntaxHighlightProvider => null`):
  - Fast synchronous lexer (**Layer 0**) for immediate responsiveness when opening a file and on every keystroke.
- **`ISemanticHighlightProvider`** (`ILanguageProvider.SemanticHighlightProvider`):
  - Asynchronous analyzer (**Layer 1**) running off the UI thread with debounce (`120 ms`) and `CancellationTokenSource`.
  - Returns `SemanticHighlightResult(DocumentVersion, Spans)`; `result.DocumentVersion == currentDocument.Version` is verified before applying results to the UI.
  - The `HighlightsInvalidated` event notifies open editors to re-request semantic highlights once solution analysis finishes.
- **`IDiagnosticProvider`** (`ILanguageProvider.DiagnosticProvider`):
  - Returns `DiagnosticResult(DocumentVersion, Diagnostics)` for real-time squiggle underlines and hover tooltips.
- **`IBackgroundTaskService`** (`IPluginContext.Tasks`):
  - Lets plugins report background jobs (`BackgroundTaskInfo` with `Title`, `Detail`, `Completed`, `Total`) to the IDE status bar.
- **`IWorkspaceContext`** (`IPluginContext.Workspace`):
  - Notifies plugins when a solution root folder is opened or closed (`RootPath`, `WorkspaceOpened`, `WorkspaceClosed`) and when files in the workspace are created, modified, deleted, or renamed externally (`FilesChanged` with `WorkspaceFilesChangedEventArgs`, `WorkspaceFileChange`, and `WorkspaceFileChangeKind`).
- **`HighlightClassifications`**:
  - `syntax.keyword`, `syntax.type`, `syntax.method`, `syntax.string`, `syntax.number`, `syntax.comment`.

---

## 2. Layer Merging and Core Services (`NetStar.Core`)

- **`HighlightSpanMerger`**: normalizes spans and merges Layer 0 with Layer 1 (semantic spans take precedence).
- **`BackgroundTaskService`**: thread-safe task registry displayed on the right side of the status bar.
- **`WorkspaceContext`**: tracks the active `RootPath`, manages a `WorkspaceFileWatcher`, and raises `WorkspaceOpened`, `WorkspaceClosed`, and `FilesChanged`.
- **`WorkspaceFileWatcher`**: debounced recursive `FileSystemWatcher` ignoring `.git`, `.ns`, `.vs`, `.idea`, `bin`, `obj`, and `node_modules`. Coalesces rapid bursts of external writes (e.g., code generation tools or `git` operations) and signals `RequiresFullRescan` on watcher overflow.
- **`CacheService`**: stores data under `<SolutionRoot>/.ns/cache/{pluginId}/` and supports switching roots via `SetSolutionRoot`.
- **`ClearCacheCommand`** (`netstar.cache.clearAndReload`): clears `.ns/cache/` and raises `CacheInvalidated`, prompting the C# plugin to reset its `AdhocWorkspace` and re-run analysis.

---

## 3. Implementation in `NetStar.Plugin.CSharp`

| Class | Purpose |
| --- | --- |
| `CSharpSyntaxHighlighter` | Fast lexer (Layer 0) without Roslyn for immediate highlighting of keywords, strings, chars, numbers, comments, and .NET 10+ file-based app directives (`#:package`, `#:sdk`, `#:property`, `#:project`). |
| `CSharpWorkspaceService` | Manages the Roslyn `AdhocWorkspace` (enabling the `FileBasedProgram` parse feature exclusively for standalone `.cs` files containing `#:` directives outside any `.csproj`/`.fsproj`/`.vbproj` directory via dedicated per-file Roslyn projects, while keeping project files on standard parse options so `CS9298` is still reported there), loads BCL references from `TRUSTED_PLATFORM_ASSEMBLIES`, and syncs disk files and open documents by ID/path and version. |
| `FileBasedPackageReferenceResolver` | Cross-platform resolver (Windows/macOS/Linux) that parses `#:package <Id>[@<Version>]` directives from standalone file-based C# apps, resolves `ref/`/`lib/` assemblies and transitive `.nuspec` dependencies from `NUGET_PACKAGES` or `~/.nuget/packages`, and supplies them as Roslyn `MetadataReference`s to the file's dedicated `NetStar.CSharp.FileBased` project. |
| `CSharpAnalysisCache` | Disk cache at `.ns/cache/netstar.plugin.csharp/manifest.json`. Uses `XxHash64` for both the **Solution Fingerprint** (full reset when `.sln`/`.csproj`/props/assets/Roslyn version change) and incremental per-file invalidation. |
| `CSharpSolutionAnalyzer` | Asynchronously analyzes `.cs` files in the solution, reports progress to `IBackgroundTaskService` (task `netstar.plugin.csharp.analysis`), persists cache, and upon completion enables `EnableSemanticClassification` and `EnableSemanticDiagnostics` and raises `HighlightsInvalidated`. |
| `CSharpSemanticHighlightProvider` | Roslyn provider (Layer 1). Highlights common tokens during initialization; after solution analysis completes, classifies types (`syntax.type`) and methods/constructors/local functions/calls (`syntax.method`). |
| `CSharpCompletionProvider` | Roslyn auto-completion (`SemanticModel.LookupSymbols` without MEF/Features dependencies) over the shared `CSharpWorkspaceService`. Supports member completion after `.`, local symbols, types (including implicit usings), and keywords. |
| `CSharpDiagnosticProvider` | Roslyn `IDiagnosticProvider` for real-time error and warning highlighting while typing. Reports syntax errors immediately; `CSharpSolutionAnalyzer` enables semantic diagnostics (`EnableSemanticDiagnostics`) after solution analysis completes to avoid false positives. |

---

## 4. Status Bar and Editor (`NetStar.Avalonia`)

- **`MainWindow`**: displays active background tasks in the status bar (`BackgroundTaskPanel`: indicator dot, `Roslyn · X/Y (file.cs)` text, and progress bar) using `{DynamicResource ...}` tokens.
- **`DocumentHighlighter`**: subscribes to `ISemanticHighlightProvider.HighlightsInvalidated` and calls `IDiagnosticProvider` asynchronously (debounced, with `CancellationTokenSource` and `DocumentVersion` checks). Shifts existing diagnostic spans while typing so underlines stay stable.
- **`CodeEditorControl`**: renders `Error` and `Warning` diagnostics as wavy squiggles (`StreamGeometry`) and `Info` diagnostics as dotted lines using `{DynamicResource Token.Diagnostic.*}` tokens, updates minimap markers, and shows hover tooltips (`Id: Message`) on mouseover.
- **`DocumentCompletionController`**: triggers `ICompletionProvider` in the background with `CancellationTokenSource` (immediately on `Ctrl+Space` or `.`, debounced while typing). Supports `↑`/`↓` navigation, `Enter`/`Tab` accept, `Esc` dismiss, and displaying item `Detail`.

---

## 5. Live External File Sync, Conflict Handling, and Cache Reset

- **Automatic Roslyn sync**: `CSharpPlugin` subscribes to `IWorkspaceContext.FilesChanged` and forwards changes to `CSharpSolutionAnalyzer.HandleFileChanges`.
  - Newly created, modified, renamed, or deleted `.cs` files (and newly created directories containing `.cs` files) are incrementally synced into or removed from the Roslyn `AdhocWorkspace`, and `HighlightsInvalidated` is raised so open editors immediately re-evaluate diagnostics and highlighting without needing to open every new file.
  - Changes to `.razor`, `.xaml`, or `.axaml` files refresh generated component/code-behind stubs via `SyncProjectContext`.
  - Changes to `.csproj`, `.sln`, `.slnx`, `Directory.Build.props`, `Directory.Packages.props`, or `project.assets.json` (or `RequiresFullRescan`) trigger a full solution re-analysis.
- **Open document reload & conflict prompt (`MainWindow` / `ExplorerDialogs`)**:
  - When an open file changes on disk and its content differs from the editor buffer:
    - Clean documents (`!IsDirty`) are automatically reloaded from disk via `TextDocument.ReloadContent`, clearing stale diagnostics and updating the status bar.
    - Dirty documents (`IsDirty`) display a conflict dialog (`ExplorerDialogs.ShowFileConflictAsync`) asking the user to either **Reload from Disk** (discarding unsaved changes) or **Save Current Version** (overwriting the file on disk).
- **Manual safety net**: **File → Force Delete and Reload Cache** executes `CacheService.ClearAllAndNotifyAsync()` (`netstar.cache.clearAndReload`), deleting `.ns/cache/` recursively and resetting/re-running Roslyn analysis from scratch.
