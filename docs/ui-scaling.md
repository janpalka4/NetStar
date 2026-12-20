# Měřítko UI (UI Scaling) a panel Přizpůsobení

NetStar umožňuje živě měnit měřítko celého rozhraní (textu, ikon, mezer i ovládacích prvků) bez restartu aplikace.

## Architektura

- **`NetStar.Core.Settings.UiSettingsService`**:
  - Rozsah měřítka: **`0.75` – `2.00`** (`75 %` – `200 %`), výchozí hodnota `1.0`, krok `0.1` (`10 %`).
  - Persistuje nastavení do `AppData/NetStar/ui-settings.json` a při poškozeném souboru se bezpečně vrátí na `1.0`.
  - Vyvolává událost `UiScaleChanged`.
- **Příkazy (`IIdeCommand`)**:
  - `ui.scale.increase` (`Ctrl+OemPlus`)
  - `ui.scale.decrease` (`Ctrl+OemMinus`)
  - `ui.scale.reset` (`Ctrl+D0`)
- **`NetStar.Avalonia`**:
  - `CustomizationPanel` — sdílený shadcn panel s výběrem motivu a ovládáním měřítka (posuvník, tlačítka `−` / `+` a **Obnovit (100 %)**).
  - V `MainWindow` je přístupný přes horní menu **Editor → Preferences** (otevírá `PreferencesWindow`). Horní menu dále obsahuje **File** (`Open Folder...`, `Close Folder`, `Exit`) a **Edit** (`Undo`, `Redo`, `Cut`, `Copy`, `Paste` připravené pro editor).
  - V `WelcomeWindow` je `CustomizationPanel` dostupný přes popover pod tlačítkem **Přizpůsobení**.
  - Obsah oken je obalen v `LayoutTransformControl` se `ScaleTransform`, takže se text i vektorové ikony překreslují ostře a správně se přepočítává layout.
