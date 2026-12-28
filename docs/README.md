# NetStar IDE

**NetStar** is a modular, cross-platform IDE built with **C# / .NET 11** and **Avalonia UI**. It is designed around strict separation between the **Host (core)**, **SDK (minimal contracts)**, and **Plugins (extensions)**—keeping the core fast, lightweight, and completely language-agnostic.

## Screenshots

![NetStar IDE profiling](screenshots/main-window-profiler.png)
![NetStar IDE](screenshots/main-window.png)
![NetStar IDE debugging](screenshots/main-window-debug.png)

## Highlights

- **Plugin Architecture**: Extensions implement `IPlugin` against `NetStar.Sdk` and load into isolated, collectible `AssemblyLoadContext` instances.
- **Custom Text Editor**: Written from scratch on top of a **Piece Table** buffer with virtualized `DrawingContext` rendering, a sampled minimap, two-layer highlighting, wavy diagnostic squiggles with hover tooltips, completion, inlay hints, signature help, and code actions.
- **C# / .NET Support (`NetStar.Plugin.CSharp`)**: Powered by a Roslyn `AdhocWorkspace` with incremental disk caching (`.ns/cache/`), semantic highlighting, live diagnostics while typing, and code completion.
- **Build, Run & `launchSettings.json`**: Language-agnostic `ILaunchProvider` architecture with a Rider-style toolbar, live Output streaming, and `Properties/launchSettings.json` profile discovery.
- **Recursive Docking**: Arbitrarily nested binary split tree with tab groups, floating windows, persistent splitter ratios, a 5-way icon compass, and live drop preview overlays.
- **Integrated Terminal**: Multi-tab PTY-backed terminal emulator (`16 / 256 / TrueColor` ANSI colors, scrollback, alternate screen for `vim`/`htop`/`less`, direct input with no `TextBox`).
- **shadcn Design System & Themes**: Live-switchable JSON themes (`dark` / `light` bases) driven exclusively by `{DynamicResource ...}` semantic tokens, plus runtime UI scaling (`75%–200%`).
- **Localization**: Runtime switching between English (`en`), Czech (`cs`), and custom JSON language packs.

---

## Documentation Index

- [Architecture and Dependencies](architecture.md) — module overview, boundaries between Host/SDK/plugins, and plugin loading via `AssemblyLoadContext`.
- [Startup Screen, Welcome Window, and Themes](startup-and-themes.md) — splash screen with plugin loading, project selection/creation window, and the shadcn theme system.
- [Project and Solution Templates](project-templates.md) — `IProjectTemplateProvider` SDK contract, `ProjectTemplateService`, `dotnet new` integration in the C# plugin, and the two-step New Project Wizard UI.
- [Solution Explorer](solution-explorer.md) — default `TreeView` file explorer, plugin overrides (`IExplorerProvider`), and theme-driven icons.
- [UI Scaling and Customization](ui-scaling.md) — runtime text and icon scaling, settings persistence, and the **Customization** panel.
- [Preferences Window and Tab Organization](preferences.md) — resizable tabbed Preferences layout (`Appearance`, `Editor`), scrolling behavior, and taxonomy guidelines for adding new settings.
- [Custom Text Editor and Minimap](editor.md) — custom Piece Table buffer, virtualized rendering without AvaloniaEdit, minimap with markers, plugin hooks, and font customization.
- [Search Everywhere (`Ctrl+T`)](search.md) — Rider-style workspace search dialog covering fuzzy/CamelHumps files, declaration symbols, and full-text search.
- [C# Syntax Highlighting (Roslyn)](csharp-highlighting.md) — two-layer highlighting (`ISyntaxHighlightProvider` + Roslyn `ISemanticHighlightProvider` over `AdhocWorkspace`), span merging, real-time diagnostics, and semantic analysis.
- [C# Refactoring, Code Cleanup, and Clean-Code Inspections](csharp-refactoring.md) — Visual Studio shortcuts (`Ctrl+.`, `Ctrl+R, Ctrl+R`, `Ctrl+R, Ctrl+M/I/E/G`, `Ctrl+K, Ctrl+D/E`), cross-file Rename, Extract Method/Interface, Code Generation, Code Cleanup, and faded unused-code diagnostics.
- [Format Detection, Layered Highlighting, and Format Plugins](format-plugins.md) — content-based format detection (`FileFormatDetector`), `BaseLanguageId` highlight chaining, theme-aware Markdown preview, and built-in plugins for XML, JSON, YAML, HTML, CSS, SCSS, Markdown, CSV (rainbow rows), and Git utils.
- [Plugin UI Toolkit (`IUiService`)](plugin-ui.md) — declarative, framework-agnostic UI contracts in `NetStar.Sdk`, shadcn Avalonia renderer, and the standalone Git plugin UI.
- [.NET Profiler Plugin](dotnet-profiler.md) — standalone `NetStar.Plugin.DotNetProfiler` plugin with auto-show/hide panel lifecycle, live CPU/memory/thread sampling, and optional `dotnet-trace` capture.
- [WPF XAML and Avalonia AXAML Support](xaml-support.md) — layered `NetStar.Plugin.Xaml` provider with dialect detection, autocompletion (controls, attached properties, directives, markup extensions, ViewModel binding paths), diagnostics, hover docs, and formatting.
- [Localization (en / cs)](localization.md) — `ILocalizationService` contracts, built-in `en` and `cs` (`cz` alias) dictionaries, custom JSON packs, and runtime switching.
- [Recursive Docking and Window Management](docking.md) — recursive binary split tree, 5-way icon compass drag & drop, live drop preview overlay, tab groups, floating windows, and layout persistence.
- [Build, Run, and launchSettings.json](build-and-run.md) — `ILaunchProvider` contracts, `LaunchService`, Rider-like Build/Run/Stop toolbar, and `Properties/launchSettings.json` support from the C# plugin.
- [C# Debugging, Stack Trace Explorer, and Call Hierarchy](debugging.md) — DAP/`netcoredbg` backend, breakpoints, Watch, Immediate Window, Call Stack with Just My Code & exception banner, Attach to Process, Modules, Stack Trace Explorer, and Roslyn Call Hierarchy.
- [SQL Explorer & Query Editor](sql.md) — standalone `NetStar.Plugin.Sql` plugin for 6 SQL dialects (PostgreSQL, T-SQL, PL/SQL, MySQL/MariaDB, SQLite, optional IBM Db2), semantic highlighting & completion, editable results grid, CSV/JSON export, Safe Mode, Entity Designer, ER diagrams, Execution Plans, and Schema/Data Diff.
- [Integrated Terminal](terminal.md) — PTY-backed terminal session, VT100/xterm-256color screen buffer, multi-tab instances, and custom `DrawingContext` rendering.
- [Output Panel](output-panel.md) — virtualized read-only `OutputLogControl` and bounded `OutputLogBuffer` with multiline selection, copy, ANSI styling, clickable links, and live theme switching.
- [Nightly Builds & CI](nightly.md) — centralized versioning in `Directory.Build.props`, GitHub Actions CI & nightly pre-release matrix (`linux-x64`, `win-x64`, `osx-arm64`), and known limitations.

---

## How to Contribute

Contributions are welcome! Follow these guidelines to keep the codebase clean and consistent.

### Prerequisites
- **.NET 11 SDK**
- Optional on Linux/macOS: `python3` (used by the integrated terminal's PTY helper for full color and interactive support)

### Build, Test, and Run

```bash
# Build the entire solution
dotnet build

# Run the automated test suite
dotnet test

# Launch the desktop IDE
dotnet run --project src/NetStar.Desktop
```

### Contribution Workflow
1. Fork the repository and create a feature branch from `main`.
2. Make focused changes following the architecture rules below.
3. Add or update unit tests in `tests/NetStar.Tests/`.
4. Update relevant documentation in `docs/` (in **English**).
5. Ensure `dotnet build` succeeds with zero errors and `dotnet test` passes.
6. Open a pull request with a clear summary of your changes.

### Architecture Rules
- **`NetStar.Sdk`**: Keep it minimal and backwards compatible. Do not reference other solution projects or heavy packages (Avalonia, Roslyn).
- **`NetStar.Core`**: Reference only `NetStar.Sdk`. Never add language-specific or UI logic to Core.
- **`NetStar.Avalonia`**: Reference `NetStar.Core` and `NetStar.Sdk`. Follow the shadcn design system and use `{DynamicResource ...}` semantic tokens only (no hardcoded hex colors or `Brushes.*`).
- **`plugins/*`**: Reference **exclusively** `NetStar.Sdk`. Preserve MSBuild targets that copy plugin outputs and `manifest.json` into the Host's `plugins/` folder.
- **Commands**: Register new actions as `IIdeCommand` with unique `<area>.<action>` IDs.
- **Async & Cancellation**: Keep I/O, Roslyn analysis, indexing, and process execution asynchronous with `CancellationToken` support.

### Documentation Conventions
- All documentation in `docs/` must be written in **English**.
- Document every new feature, public `NetStar.Sdk` contract, and architectural change as Markdown files in `docs/`.
- When adding a new document, add a link to the **Documentation Index** above.
