# C# Refactoring, Code Cleanup, and Clean-Code Inspections

NetStar IDE provides ReSharper-style C# refactoring, code generation, code cleanup, and clean-code inspections built on Roslyn (`NetStar.Plugin.CSharp`) with **Visual Studio keyboard shortcuts**.

---

## 1. Visual Studio Keyboard Shortcuts

| Action | Shortcut | Alias |
| --- | --- | --- |
| Quick Actions & Refactorings | `Ctrl+.` | `Alt+Enter` |
| Rename Symbol (+ optional file rename) | `Ctrl+R, Ctrl+R` | `F2` |
| Extract Method | `Ctrl+R, Ctrl+M` | — |
| Extract Interface | `Ctrl+R, Ctrl+I` | — |
| Encapsulate Field | `Ctrl+R, Ctrl+E` | — |
| Remove and Sort Usings | `Ctrl+R, Ctrl+G` | — |
| Format Document | `Ctrl+K, Ctrl+D` | `Alt+Shift+F` |
| Code Cleanup (configurable profile) | `Ctrl+K, Ctrl+E` | — |
| Change Signature | `Ctrl+R, Ctrl+O` | `Ctrl+R, Ctrl+V` |
| Safe Delete | `Alt+Delete` | — |
| Undo Last Refactoring Transaction | `Ctrl+Shift+U` | — |

---

## 5. Additional Capabilities

- **Change Signature (`IChangeSignatureProvider` / `CSharpChangeSignatureProvider`)**: Interactive shadcn dialog to reorder, rename, add (with default value), and remove parameters across declarations and call sites.
- **Safe Delete (`ISafeDeleteProvider` / `CSharpSafeDeleteProvider`)**: Cross-file reference check before deleting a symbol.
- **Diff Preview & Undo Transaction (`EditorHostControl` / `RefactoringDialogs`)**: Multi-file edits (`>= 2` files) show a side-by-side/unified preview dialog with per-file checkboxes before applying; every multi-file operation pushes a reversible transaction onto `_refactoringUndoStack`.
- **Live & Postfix Templates (`ISnippetProvider` / `CSharpLiveTemplates`)**: `Tab`-triggered expansion for `prop`, `propg`, `cw`, `ctor`, `ifn`, `for`, `foreach`, `tryf`, `asyncm`, and postfix `.var`, `.return`, `.await`, `.not`, `.null`, `.notnull`, `.foreach`, `.throw`.
- **`.editorconfig` support (`CSharpEditorConfigReader`)**: Reads `dotnet_diagnostic.<ID>.severity`, `csharp_style_namespace_declarations`, `csharp_style_var_*`, and `indent_size`.
- **Gutter Lightbulb**: Clickable indicator next to the caret line whenever diagnostics are present.
- **Solution-Wide Analysis (SWEA)**: Status bar indicator dot (`ISolutionAnalysisStatusProvider`) reflecting live solution error/warning counts.
- **Configurable Code Cleanup Profile**: Persisted under `codeCleanup` in `.ns/workspace.json`.
- **Extended Inspections & Actions (`CSharpAdvancedActionsHelper`)**: Unused private methods (`NS0023`), unused parameters (`NS0024`), LINQ simplifications (`NS0025`), string concatenation → interpolation (`NS0026`), explicit interface implementation, `foreach` ↔ `for`, and `#pragma warning disable <ID>` suppression.
- **Structural Selection (`Ctrl+W` / `Ctrl+Shift+W`)**: `IStructuralSelectionProvider` / `CSharpStructuralSelectionProvider` expands and shrinks selection along enclosing AST nodes.
- **Hierarchy Refactorings (`CSharpHierarchyRefactoringHelper`)**: Extract Base Class (`<Name>Base.cs`) and Pull Member Up into the direct base class.
- **Cross-solution Namespace Rename**: `CSharpRenameProvider` updates `namespace` declarations and `using` directives across the solution.
- **Colorized Diff Preview, Vector Lightbulb & Clickable SWEA Dot**: Multi-file previews render semantic `+`/`-` colors; the gutter lightbulb is drawn as a crisp vector icon; clicking the SWEA status dot opens the Error List.
- **Interactive Tab-Stop Templates**: Live templates (`prop`, `propg`, `ctor`, `ifn`, `for`, `foreach`, `asyncm`) emit `SnippetTabStop` placeholders navigated with `Tab`.
- **Safe Delete AST Removal**: `SafeDeleteCheckResult.DeleteEdits` allows direct removal of the declaration upon confirmation.
- **Git Gutter Diff Indicators (`IGitDiffProvider` / `GitDiffProvider`)**: `NetStar.Plugin.GitUtils` parses `git diff -U0` hunks to render added/modified/deleted bars in the editor gutter.
- **Test Explorer (`TestExplorerPanel`)**: Docked panel (`DockLayoutService.TestExplorerPanelId`, toggled from **View → Test Explorer**) supporting `dotnet test --list-tests` and filtered/full test runs.
- **Keybinding Presets (`KeybindingService`)**: Built-in `VisualStudio`, `Rider`, and `VsCode` presets with `keybindings.json` overrides and conflict detection.
- **Per-Hunk Diff Preview (`DiffHunkBuilder`)**: Groups unified diff changes into toggleable hunks rendered inside `RefactoringDialogs.ShowRefactoringDiffPreviewDialogAsync`.
- **Multi-Cursor (`MultiCursorState`)**: `Alt+Click` adds secondary carets, typing inserts simultaneously across all carets, and `Escape` clears extra carets.
- **Code Folding (`CodeFoldingService`)**: Detects foldable `using` blocks, `#region/#endregion`, multi-line comments, and `{...}` blocks.
- **Git Blame & Merge Conflicts (`GitBlameAndConflictHelper`)**: Parses porcelain `git blame` output and detects/resolves `<<<<<<< / ======= / >>>>>>>` conflict blocks.
- **Move-File Namespace Sync**: `CSharpNamespaceHelper.CreateMoveFileNamespacePlan` adjusts the moved file's namespace and matching `using` directives across the solution.
- **NuGet CLI (`NuGetCliService`)**: Wraps `dotnet list/add/remove package` with structured output parsing.
- **Local History (`LocalHistoryService`)**: Automatically writes timestamped snapshots under `.ns/history/` on document save with retention pruning.
- **Per-Version Diagnostic Cache**: `CSharpDiagnosticProvider` caches diagnostic results keyed by `(DocumentId, Version, SemanticMode, ChangeGeneration)`.
- **Full UI Wiring**: Preferences **Keybindings** tab (`KeybindingsPanel`, live-dispatched in `MainWindow`), docked **NuGet Packages** panel (`NuGetManagerPanel` with live NuGet.org search), docked **Git** tool window (`GitToolPanel`), **Local History...** dialog (`LocalHistoryDialog`), code folding with zero-height Y-coordinate mapping (`GetLineTopY` / `GetLineIndexFromDocumentY`), sticky scroll header, word-occurrence highlighting, inline Git blame ghost text, merge conflict resolution menu actions, multi-cursor `Backspace`/`Delete`/`Ctrl+Alt+D` with single-step batched Undo/Redo (`BeginUndoGroup`/`EndUndoGroup`), per-hunk diff application, cross-file `Pull Member Up`, solution-wide Error List synced from SWEA diagnostics, automatic namespace adjustment on file move (`Cut+Paste` and Drag & Drop via `INamespaceMoveAdjuster`), and clickable gutter `▶` test icons with per-test pass/fail indicators and **Debug Test** button.

---

## 2. SDK Contracts (`NetStar.Sdk`)

- `IRenameProvider`: `PrepareRenameAsync` and `RenameAsync` returning cross-file `RenameResult` (including optional file rename).
- `ICodeCleanupProvider`: `CleanupAsync` across `CodeActionScope.File`, `CodeActionScope.Project`, or `CodeActionScope.Solution`.
- `ICodeActionProvider`: includes optional selection overload `GetCodeActionsAsync(document, selectionStart, selectionEnd, ct)`.
- `CodeActionItem`: supports `Scope`, `AdditionalFileEdits`, `Category` (`QuickFix`, `Refactoring`, `Generate`), `NewFilePath`, and `NewFileContent`.
- `DiagnosticItem`: supports `IsFaded` to visually dim unused code using the `syntax.faded` theme token.

---

## 3. Clean-Code Inspections (`CSharpCleanCodeAnalyzer`)

| ID | Description | Severity | Visual |
| --- | --- | --- | --- |
| `NS0001` | Missing or mismatched namespace relative to `.csproj` + folder structure | Warning | Squiggle |
| `CS8019` | Unused `using` directive | Info | **Faded** |
| `NS0010` | Unused private field | Info | **Faded** |
| `NS0011` | Private field can be made `readonly` | Info | Dotted |
| `NS0012` | Naming conventions (`PascalCase`, `_camelCase`, `I*`, `*Async`) | Info / Warning | Dotted / Squiggle |
| `NS0013` | Empty `catch` / `if` block | Warning / Info | Squiggle / Dotted |
| `NS0014` | Redundant `else` after terminating statement | Info | Dotted |
| `NS0015` | Block-scoped namespace can be file-scoped | Info | Dotted |
| `NS0017` | `async void` method (excluding event handlers) | Warning | Squiggle |
| `NS0018` | Blocking `.Result` / `.Wait()` call | Warning | Squiggle |
| `NS0019` | `string.Format` can be converted to interpolation | Info | Dotted |
| `NS0020` | `TODO` / `FIXME` / `HACK` comment | Info | Dotted |
| `NS0021` | Long method (> 60 lines) or > 6 parameters | Info | Dotted |
| `NS0022` | Object creation can use target-typed `new()` | Info | Dotted |

---

## 4. Refactorings & Code Generation

- **Rename (`CSharpRenameProvider`)**: Cross-file symbol rename via Roslyn `SymbolFinder`, constructor/destructor sync, identifier validation, and optional file rename.
- **Using & namespace cleanup (`CSharpUsingCleanupHelper`)**: Remove unused usings, sort usings (`System.*` first), remove & sort, block ↔ file-scoped namespace (`In File`, `In Project`, `In Solution`).
- **Context refactorings (`CSharpRefactoringHelper`)**: Explicit type ↔ `var`, target-typed `new()`, collection expressions `[...]`, invert `if` / guard clause, `if` ↔ ternary, remove/add braces, block ↔ expression body (`=>`), `string.Format` → interpolation, `ArgumentNullException.ThrowIfNull`, make field `readonly`, naming fix, introduce local variable, inline local variable.
- **Code generation (`CSharpCodeGenerationHelper`)**: Generate constructor, create & initialize field from parameter, implement interface (`NotImplementedException`), implement abstract class, generate `Dispose` pattern, generate `ToString`, generate `Equals`/`GetHashCode`, generate method stub from unresolved call.
- **Structural (`CSharpStructuralRefactoringHelper`)**: Extract Method (`DataFlowAnalysis`), Extract Interface (creates `I<Name>.cs`), Move Type to Matching File (creates `<Name>.cs`), Encapsulate Field.
- **Code Cleanup (`CSharpCodeCleanupProvider`)**: Removes & sorts usings, fixes `NS0001` namespaces, converts block-scoped namespaces to file-scoped, and formats with `CSharpDocumentFormatter` across File / Project / Solution.
- **Bulk Preview**: Multi-file operations affecting more than 5 files display a shadcn confirmation dialog (`RefactoringDialogs.ShowRefactoringPreviewDialogAsync`) before modifying files.
