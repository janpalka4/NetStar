# NetStar IDE Documentation

This directory contains technical and developer documentation for the **NetStar** repository.

## Contents
- [Architecture and Dependencies](architecture.md) — module overview, boundaries between Host/SDK/plugins, and plugin loading via `AssemblyLoadContext`.
- [Startup Screen, Welcome Window, and Themes](startup-and-themes.md) — splash screen with plugin loading, project selection/creation window, and the shadcn theme system.
- [Solution Explorer](solution-explorer.md) — default `TreeView` file explorer, plugin overrides (`IExplorerProvider`), and theme-driven icons.
- [UI Scaling and Customization](ui-scaling.md) — runtime text and icon scaling, settings persistence, and the **Customization** panel.
- [Custom Text Editor and Minimap](editor.md) — custom Piece Table buffer, virtualized rendering without AvaloniaEdit, minimap with markers, plugin hooks, and font customization.
- [C# Syntax Highlighting (Roslyn)](csharp-highlighting.md) — two-layer highlighting (`ISyntaxHighlightProvider` + Roslyn `ISemanticHighlightProvider` over `AdhocWorkspace`), span merging, real-time diagnostics, and semantic analysis.
- [Localization (en / cs)](localization.md) — `ILocalizationService` contracts, built-in `en` and `cs` (`cz` alias) dictionaries, custom JSON packs, and runtime switching.
- [Recursive Docking and Window Management](docking.md) — recursive binary split tree, 5-way icon compass drag & drop, live drop preview overlay, tab groups, floating windows, and layout persistence.
- [Build, Run, and launchSettings.json](build-and-run.md) — `ILaunchProvider` contracts, `LaunchService`, Rider-like Build/Run/Stop toolbar, and `Properties/launchSettings.json` support from the C# plugin.
- [Integrated Terminal](terminal.md) — PTY-backed terminal session, VT100/xterm-256color screen buffer, multi-tab instances, and custom `DrawingContext` rendering.

## Documentation Conventions
- All documentation in `docs/` must be written in **English**.
- Document every new feature, public `NetStar.Sdk` contract, and architectural change as Markdown files in `docs/`.
- When adding a new document, add a link to this index.
