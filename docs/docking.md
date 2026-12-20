# Rekurzivní dokování a přesun oken

NetStar IDE používá rekurzivní binární split strom (`DockNode`), který umožňuje libovolně vnořené horizontální i vertikální rozdělování panelů, skupiny záložek, plovoucí okna a perzistenci rozložení i poměrů splitterů.

## Datový model (`NetStar.Core`)

- **[DockTree.cs](../src/NetStar.Core/Docking/DockTree.cs)**:
  - `DockNode` — polymorfní JSON uzel (`$type`: `"split"` / `"leaf"`).
  - `DockSplitNode` — vnitřní uzel rozdělující prostor (`Orientation`: `Horizontal` / `Vertical`, `Ratio` v rozsahu `0.10..0.90`, `First`, `Second`).
  - `DockLeafNode` — listový uzel reprezentující skupinu záložek (`PanelIds`, `ActivePanelId`).
  - `DockDropPosition` — `Center`, `Left`, `Right`, `Top`, `Bottom`.
- **[DockLayoutService.cs](../src/NetStar.Core/Docking/DockLayoutService.cs)**:
  - `RootNode` — kořen rekurzivního stromu.
  - `DockPanelRelative(panelId, targetPanelId, position)` — přesune panel jako záložku (`Center`) nebo rekurzivně rozdělí cílový list novým `DockSplitNode`.
  - `SetSplitRatio(splitNodeId, ratio)` — uloží nový poměr splitteru.
  - `ActivatePanel(panelId)` — přepne aktivní záložku v příslušném listu.
  - `MovePanel(panelId, DockZone)` / `SetPanelVisible(...)` / `ResetToDefault()` — zachovaná zpětná kompatibilita.
  - Prázdné větve se automaticky odstraňují/kolabují.
  - Starší ploché `dock-layout.json` bez `RootNode` se automaticky migrují do stromu.
  - Dynamické dokumentové panely (`doc:*`) se do `dock-layout.json` neukládají.

## UI (`NetStar.Avalonia`)

- **[DockHostControl.axaml](../src/NetStar.Avalonia/Docking/DockHostControl.axaml)** / **[DockHostControl.axaml.cs](../src/NetStar.Avalonia/Docking/DockHostControl.axaml.cs)**:
  - Rekurzivně vykresluje `DockSplitNode` (pomocí `Grid` se `Star` poměry a `GridSplitter`y s živým ukládáním poměru při `DragCompleted`) i `DockLeafNode` (hlavička s přetahovatelnými záložkami, tlačítky Float/Hide a obsahem aktivního panelu).
  - Skryté větve se automaticky kolabují, aby viditelné panely využily celý prostor.
  - **5-směrný drag & drop na každém listu**: při tažení záložky se na každém listu zobrazí cílové oblasti `Left`, `Right`, `Top`, `Bottom` a `Center`, takže lze rekurzivně rozdělit jakýkoliv panel v libovolné hloubce.
  - **Kontextové menu záložky**: Rozdělit vlevo / vpravo / nahoru / dolů, Plovoucí okno, Skrýt panel (u `doc:` panelů i návrat do hlavního editoru / zavření).
  - Veškeré barvy používají `{DynamicResource Theme.*}` tokeny.

## Testy
- `tests/NetStar.Tests/DockLayoutServiceTests.cs` (včetně testů hlubokého rekurzivního dělení, perzistence poměru, slučování záložek a migrace starého JSONu).
