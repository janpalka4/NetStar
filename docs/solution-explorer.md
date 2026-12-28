# Solution Explorer

NetStar ships a default file-system explorer designed to be **fully overridable by plugins** (for example, a `.NET` solution explorer).

## Architecture and Plugin Overrides

- **`NetStar.Sdk`**:
  - `ExplorerNode` — tree node (`Id`, `Name`, `FullPath`, `IsDirectory`, `IconKey`, `HasChildren`).
  - `IExplorerProvider` — provider contract exposing `Id`, `DisplayName`, `Priority`, `CanHandle(rootPath)`, `GetRootsAsync(...)`, and `GetChildrenAsync(...)`.
  - `IPluginContext.RegisterExplorerProvider(IExplorerProvider provider)` — registers a custom explorer from a plugin.
- **`NetStar.Core`**:
  - `FileSystemExplorerProvider` — default file explorer with priority `0`. Lists folders before files (alphabetically), skips `.git`, and maps file extensions to semantic `IconKey` values (`folder`, `file.csharp`, `file.solution`, `file.project`, `file.json`, `file.markdown`, `file.config`, `file`).
  - `ExplorerService` — manages registered providers and resolves the highest-`Priority` provider where `CanHandle(rootPath) == true`.
- **`NetStar.Avalonia`**:
  - `SolutionExplorerControl` — `TreeView` with lazy child loading, refresh on `ProvidersChanged`, and live icon updates on `ThemeChanged`.

## Overriding the Default Explorer from a Plugin

```csharp
public void Initialize(IPluginContext context)
{
    context.RegisterExplorerProvider(new DotNetSolutionExplorerProvider());
}
```

Implement `IExplorerProvider` with `Priority > 0` (e.g. `100`) and check for `.sln` / `.slnx` / `.csproj` in `CanHandle(rootPath)`. `ExplorerService` switches explorers automatically with no core changes.

## Automatic Refresh (File Watching)

The explorer updates automatically via the optional `IExplorerChangeNotifier` interface in `NetStar.Sdk`:

- `FileSystemExplorerProvider` implements `IExplorerChangeNotifier` through `FileSystemExplorerWatcher` (a wrapper around `FileSystemWatcher` with a `150 ms` debounce).
- Watches `Created`, `Deleted`, `Renamed`, and `Error` events; ignores changes inside `.git`.
- `SolutionExplorerControl` refreshes only the affected expanded folder (or does a full refresh when multiple folders change simultaneously) while **preserving expanded tree branches**.
- Custom plugin explorers may optionally implement `IExplorerChangeNotifier` to support automatic updates.

## Theme-Based Icon Customization

Theme JSON files can customize both **icon colors** (`tokens` section) and **vector shapes** (`icons` section, SVG path format):

```json
{
  "tokens": {
    "icon.folder": "#A1A1AA",
    "icon.folderOpen": "#FAFAFA",
    "icon.file.csharp": "#C084FC"
  },
  "icons": {
    "folder": "M3 7a2 2 0 0 1 2-2h4l2 2h8a2 2 0 0 1 2 2v8a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2z",
    "file.csharp": "M6 2h8l5 5v13a2 2 0 0 1-2 2H6a2 2 0 0 1-2-2V4a2 2 0 0 1 2-2z M14 2v6h5"
  }
}
```

Missing or empty entries automatically fall back to the base theme (`dark` / `light`).

## Context Menu and File Operations

Right-clicking any item in `SolutionExplorerControl` selects the node under the pointer and opens a context menu tailored to directories or files:

- **Directories**: `New File...`, `New Folder...`, `Cut`, `Copy`, `Paste`, `Rename...`, `Delete`, `Copy Path`, `Copy Relative Path`, `Reveal in File Manager`, `Refresh`, `Properties...`
  - `Cut`, `Copy`, `Rename...`, and `Delete` are disabled for the currently open workspace root directory.
- **Files**: `Open`, `Cut`, `Copy`, `Rename...`, `Delete`, `Copy Path`, `Copy Relative Path`, `Reveal in File Manager`, `Properties...`
- **Keyboard shortcuts**: `Enter` opens the selected file, `F2` renames the selected item, and `Delete` prompts to delete it.

All file mutations and metadata queries are encapsulated in `NetStar.Core.Explorer.FileSystemOperations` (`CreateFile`, `CreateDirectory`, `Rename`, `Delete`, `CopyOrMove`, `GetProperties`, `FormatSize`, `TryRemapPath`). Dialog prompts are rendered in `ExplorerDialogs` using semantic `{DynamicResource Theme.*}` tokens. When an item is renamed, `SolutionExplorerControl` raises `PathRenamed` with `(OldPath, NewPath)` so open editor tabs and docked document panels can update their bound path, title, and language provider immediately.
