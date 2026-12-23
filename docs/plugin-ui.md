# Plugin UI Toolkit (`IUiService`)

NetStar plugins can create dockable tool windows, contribute menu items, open files, show message dialogs, and update the status bar **without referencing Avalonia**.

All contracts live in `NetStar.Sdk` (`IUiService.cs`), state management lives in `NetStar.Core` (`PluginUiService`), and rendering into shadcn-styled Avalonia controls happens inside `NetStar.Avalonia` (`PluginUiHostPanel`).

---

## Architecture

1. **`NetStar.Sdk/IUiService.cs`**
   - `IUiService` exposed via `IPluginContext.Ui` (optional default property for backwards compatibility).
   - Declarative, framework-agnostic `UiElement` hierarchy:
     - Layout: `UiStack`, `UiGrid`, `UiBorder`, `UiScrollView` (vertical scrolling by default with `HorizontalScroll = false` to constrain child width and enable ellipsis trimming), `UiSeparator`
     - Content & input: `UiText`, `UiBadge`, `UiButton` (supports `HorizontalContentAlignment` and `TrimEllipsis`), `UiTextInput`, `UiEmptyState`
   - Dialogs, virtual documents, clipboard, and Explorer context menus:
     - `ShowMessageAsync`, `ShowConfirmAsync`
     - `OpenFileAsync`, `OpenTextDocumentAsync`
     - `SetClipboardTextAsync`
     - `RegisterContextMenuItem` / `UnregisterContextMenuItem` (`UiContextMenuItemRegistration` with optional submenu `Group`, `IsVisible`, and `IsEnabled` predicates)
   - Semantic tokens only: `UiButtonVariant` (`Primary`, `Secondary`, `Ghost`, `Destructive`) and `UiColorToken` (`Muted`, `Primary`, `Destructive`, `Syntax*`, `Diagnostic*`). No hardcoded colors or UI brushes.
   - `IUiPanelHandle` for controlling registered panels and performing in-place updates by element `Key` (`SetText`, `SetEnabled`, `ReplaceChildren`) so interactive inputs keep keyboard focus.

2. **`NetStar.Core/UI/PluginUiService.cs`**
   - Framework-agnostic implementation that tracks registered panels and menu items and raises events for the UI host.
   - Fully unit-testable without Avalonia.

3. **`NetStar.Avalonia/UI/PluginUiRenderer.cs`**
   - `PluginUiHostPanel` translates `UiElement` trees into Avalonia controls bound exclusively to `{DynamicResource ...}` / `GetResourceObservable(...)` semantic tokens and shadcn style classes.
   - Maintains keyed control maps for focus-preserving in-place updates.

---

## Standalone Git Plugin (`NetStar.Plugin.GitUtils`)

Git support is consolidated into the standalone `NetStar.Plugin.GitUtils` plugin:
- Language support: syntax highlighting for `.gitignore`, `.gitattributes`, `.gitmodules`, `.gitconfig`, `.mailmap`, `COMMIT_EDITMSG`, `MERGE_MSG`, `TAG_EDITMSG`.
- Editor integration: gutter diff indicators (`IGitDiffProvider`), inline blame (`IGitBlameProvider`), and merge conflict helpers (`GitBlameAndConflictHelper`).
- UI integration via `IUiService` (`GitToolPanelController`):
  - Dockable **Git** tool panel (`netstar.plugin.git.panel`) with branch & change summary header, Fetch / Pull / Push / Stage All / Unstage All / Stash / Pop actions, commit message input, scrollable grouped sections (**Staged Changes**, **Changes**, **Untracked Files**, **Recent Commits**), per-file **Diff**, **Stage/Unstage**, and **Revert** actions.
  - Solution Explorer **Git** context menu (`Add to VCS` for untracked files, `Show Diff`, `Stage File`, `Unstage File`, `Revert Changes…`, `Show Blame`, `Copy Path Relative to Repo`).
  - Automatic confirmation dialog (`Add File to Git?`) when a new non-ignored file is created inside a Git repository.
  - **View → Git** menu item (`netstar.plugin.git.menu.toggle`).
  - Commands: `git.togglePanel`, `git.refresh`, `git.stageAll`, `git.unstageAll`, `git.fetch`, `git.pull`, `git.push`, `git.stash`, `git.stashPop`.
