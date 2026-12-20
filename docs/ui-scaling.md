# UI Scaling and Customization Panel

NetStar supports live scaling of the entire interface (text, icons, spacing, and controls) without restarting the application.

## Architecture

- **`NetStar.Core.Settings.UiSettingsService`**:
  - Scale range: **`0.75` – `2.00`** (`75 %` – `200 %`), default `1.0`, step `0.1` (`10 %`).
  - Persists settings to `AppData/NetStar/ui-settings.json` and safely falls back to `1.0` if the file is corrupt.
  - Raises the `UiScaleChanged` event.
- **Commands (`IIdeCommand`)**:
  - `ui.scale.increase` (`Ctrl+OemPlus`)
  - `ui.scale.decrease` (`Ctrl+OemMinus`)
  - `ui.scale.reset` (`Ctrl+D0`)
- **`NetStar.Avalonia`**:
  - `CustomizationPanel` — shared shadcn panel containing the language selector, theme selector, and scale controls (slider, `−` / `+` buttons, and **Reset (100 %)**).
  - Accessible in `MainWindow` via **Editor → Preferences** (`PreferencesWindow`). The top menu bar also contains **File** (`Open Folder...`, `Close Folder`, `Exit`), **Edit** (`Undo`, `Redo`, `Cut`, `Copy`, `Paste`), **View**, and **Build**.
  - Accessible in `WelcomeWindow` via the popover under **Customize**.
  - Window content is wrapped in a `LayoutTransformControl` with `ScaleTransform` so text and vector icons remain sharp and layout recalculates cleanly.
