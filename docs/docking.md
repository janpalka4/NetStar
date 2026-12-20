# Recursive Docking and Window Management

NetStar IDE uses a recursive binary split tree (`DockNode`) that enables arbitrarily nested horizontal and vertical splits, tab groups, floating windows, and full persistence of both layout structure and splitter ratios.

## Data Model (`NetStar.Core`)

- **[DockTree.cs](../src/NetStar.Core/Docking/DockTree.cs)**:
  - `DockNode` — polymorphic JSON node (`$type`: `"split"` / `"leaf"`).
  - `DockSplitNode` — internal node splitting space (`Orientation`: `Horizontal` / `Vertical`, `Ratio` clamped to `0.10..0.90`, `First`, `Second`).
  - `DockLeafNode` — leaf node representing a tab group (`PanelIds`, `ActivePanelId`).
  - `DockDropPosition` — `Center`, `Left`, `Right`, `Top`, `Bottom`.
- **[DockLayoutService.cs](../src/NetStar.Core/Docking/DockLayoutService.cs)**:
  - `RootNode` — root of the recursive tree.
  - `DockPanelRelative(panelId, targetPanelId, position)` — tabs a panel into the target leaf (`Center`) or recursively splits the target leaf with a new `DockSplitNode`.
  - `SetSplitRatio(splitNodeId, ratio)` — persists the updated splitter ratio.
  - `ActivatePanel(panelId)` — switches the active tab within its leaf.
  - `MovePanel(panelId, DockZone)` / `SetPanelVisible(...)` / `ResetToDefault()` — preserved for backwards compatibility.
  - Empty branches automatically prune and collapse.
  - Legacy flat `dock-layout.json` files without `RootNode` automatically migrate into the tree.
  - Dynamic document panels (`doc:*`) are excluded from `dock-layout.json`.

## UI (`NetStar.Avalonia`)

- **[DockHostControl.axaml](../src/NetStar.Avalonia/Docking/DockHostControl.axaml)** / **[DockHostControl.axaml.cs](../src/NetStar.Avalonia/Docking/DockHostControl.axaml.cs)**:
  - Recursively renders `DockSplitNode` (using `Grid` star ratios and `GridSplitter` controls that persist ratios on `DragCompleted`) and `DockLeafNode` (header with draggable tabs, Float/Hide actions, and active panel content).
  - Hidden branches collapse automatically so visible panels fill the available space.
  - **5-way icon compass on every leaf**: while dragging a tab, a compact icon cross (`Left`, `Right`, `Top`, `Bottom`, `Center` with localized tooltips) appears in every leaf, allowing recursive splits at any depth.
  - **Live drop preview overlay**: hovering over a compass icon highlights the exact target half (or full leaf for `Center`) with a translucent `Theme.Primary` fill and `Theme.Ring` outline.
  - **Tab context menu**: Split Left / Right / Top / Bottom, Float Window, Hide Panel (plus Return to Editor / Close for `doc:` panels).
  - All colors use `{DynamicResource Theme.*}` tokens.

## Tests
- `tests/NetStar.Tests/DockLayoutServiceTests.cs` (covers deep recursive splits, ratio persistence, tab grouping, and legacy JSON migration).
