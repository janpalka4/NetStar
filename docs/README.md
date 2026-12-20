# Dokumentace NetStar IDE

Tento adresář obsahuje technickou a vývojářskou dokumentaci pro repozitář **NetStar**.

## Obsah
- [Architektura a závislosti](architecture.md) — přehled modulů, hranic mezi Hostem/SDK/pluginy a načítání pluginů přes `AssemblyLoadContext`.
- [Startovací obrazovka, uvítací okno a motivy](startup-and-themes.md) — splash screen s načítáním pluginů, okno výběru/vytvoření projektu a shadcn theme systém.
- [Průzkumník řešení (Solution Explorer)](solution-explorer.md) — výchozí `TreeView` průzkumník souborů, přepsání přes pluginy (`IExplorerProvider`) a ikony řízené motivem.
- [Měřítko UI a Přizpůsobení](ui-scaling.md) — škálování textu a ikon za běhu, perzistence nastavení a panel **Přizpůsobení**.
- [Vlastní textový editor a minimapa](editor.md) — vlastní Piece Table buffer, virtualizované vykreslování bez AvaloniaEdit, minimapa se značkami, plugin hooky a přizpůsobení písma.
- [C# syntax highlighting (Roslyn)](csharp-highlighting.md) — dvouvrstvé zvýrazňování (`ISyntaxHighlightProvider` + Roslyn `ISemanticHighlightProvider` nad `AdhocWorkspace`), slučování spanů a příprava na sémantickou analýzu metod/tříd.
- [Lokalizace (en / cs)](localization.md) — kontrakty `ILocalizationService`, vestavěné slovníky `en` a `cs` (alias `cz`), uživatelské JSON balíčky a přepínání za běhu.
- [Docking a přesun oken](docking.md) — dokovací zóny (`Left`, `Right`, `Bottom`, `Center`), drag & drop, záložky, plovoucí okna a perzistence rozložení.
- [Build, spuštění a launchSettings.json](build-and-run.md) — kontrakty `ILaunchProvider`, `LaunchService`, Rider-like toolbar Build/Run/Stop a podpora `Properties/launchSettings.json` z C# pluginu.
- [Integrovaný terminál](terminal.md) — `TerminalSession` v jádře, ANSI čištění výstupu, dokovatelný `TerminalControl` (`Ctrl+\``), historie příkazů a životní cyklus shellu.

## Konvence dokumentace
- Všechny nové funkcionality, veřejné kontrakty v `NetStar.Sdk` a změny architektury musí být zdokumentovány ve formátu Markdown v této složce (`docs/`).
- Při přidání nového dokumentu přidej odkaz do tohoto rozcestníku.
