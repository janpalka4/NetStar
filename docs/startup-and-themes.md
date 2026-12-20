# Startovací obrazovka, uvítací okno a motivy

Tento dokument popisuje tok spuštění aplikace **NetStar Desktop**, asynchronní načítání pluginů a systém motivů založený na **shadcn/ui** tokenech.

## Tok spuštění aplikace

```text
App.OnFrameworkInitializationCompleted
  ├── ThemeService + AvaloniaThemeApplier (připojí sémantické tokeny)
  ├── SplashWindow (banner bez rámečku)
  │     └── PluginLoader.LoadFromDirectoryAsync(pluginsDir, progress)
  │           └── aktualizace progress baru a stavu přes Dispatcher.UIThread
  ├── WelcomeWindow (výběr / vytvoření projektu / pokračování bez kódu)
  │     └── RecentSolutionsService (nedávné projekty v AppData/NetStar/recent-solutions.json)
  └── MainWindow (otevřené řešení, nový projekt nebo režim bez kódu)
```

Během přechodu mezi `SplashWindow`, `WelcomeWindow` a `MainWindow` běží aplikace v režimu `ShutdownMode.OnExplicitShutdown`. Teprve po otevření `MainWindow` se přepne na `ShutdownMode.OnMainWindowClose`.

## Motivy (Themes) a sémantické tokeny

- Kontrakty jsou v `NetStar.Sdk` (`ThemeDefinition`, `IThemeService`).
- Správu a validaci JSON souborů motivů zajišťuje `NetStar.Core.Themes.ThemeService`.
  - Výchozí motivy: `netstar.dark-zinc` (`base: "dark"`) a `netstar.light-zinc` (`base: "light"`).
  - Neplatné nebo chybějící barevné tokeny se bezpečně doplní ze základního motivu (`base`).
  - Poškozené JSON soubory motivů se ignorují bez pádu aplikace.
- `NetStar.Avalonia.Themes.AvaloniaThemeApplier` reaguje na událost `ThemeChanged` a zapisuje `SolidColorBrush` / `Color` zdroje do centrálního `ResourceDictionary` (`Theme.*`, `Editor.*`, `Token.*`).
- Sdílené shadcn styly jsou v `src/NetStar.Avalonia/Styles/ShadcnStyles.axaml`.

## Testování

Logika motivů, nedávných projektů a asynchronního načítání pluginů je pokryta unit testy v `tests/NetStar.Tests/` (`dotnet test`).
