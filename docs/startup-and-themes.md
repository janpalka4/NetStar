# Startup Screen, Welcome Window, and Themes

This document describes the startup flow of **NetStar Desktop**, asynchronous plugin loading, and the theme system built on **shadcn/ui** semantic tokens.

## Application Startup Flow

```text
App.OnFrameworkInitializationCompleted
  ├── ThemeService + AvaloniaThemeApplier (attaches semantic tokens)
  ├── SplashWindow (frameless banner)
  │     └── PluginLoader.LoadFromDirectoryAsync(pluginsDir, progress)
  │           └── updates progress bar and status via Dispatcher.UIThread
  ├── WelcomeWindow (open / create project / continue without code)
  │     └── RecentSolutionsService (recent projects in AppData/NetStar/recent-solutions.json)
  └── MainWindow (opened solution, new project, or no-code mode)
```

During transitions between `SplashWindow`, `WelcomeWindow`, and `MainWindow`, the app runs in `ShutdownMode.OnExplicitShutdown`. Once `MainWindow` is shown, it switches to `ShutdownMode.OnMainWindowClose`.

## Themes and Semantic Tokens

- Contracts live in `NetStar.Sdk` (`ThemeDefinition`, `IThemeService`).
- JSON theme loading and validation are handled by `NetStar.Core.Themes.ThemeService`.
  - Built-in themes: `netstar.dark-zinc` (`base: "dark"`) and `netstar.light-zinc` (`base: "light"`).
  - Invalid or missing color tokens safely fall back to the base theme (`base`).
  - Corrupt theme JSON files are ignored without crashing the app.
- `NetStar.Avalonia.Themes.AvaloniaThemeApplier` subscribes to `ThemeChanged` and updates `SolidColorBrush` / `Color` resources in the central `ResourceDictionary` (`Theme.*`, `Editor.*`, `Token.*`).
- Shared shadcn styles live in `src/NetStar.Avalonia/Styles/ShadcnStyles.axaml`.

## Testing

Theme handling, recent solutions, and asynchronous plugin loading are covered by unit tests in `tests/NetStar.Tests/` (`dotnet test`).
