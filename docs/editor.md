# Vlastní textový editor a minimapa

NetStar používá **vlastní textový editor napsaný od začátku** bez závislosti na AvaloniaEdit. Jádro editoru zobrazuje prostý text, je optimalizované pro velké soubory a poskytuje připravené rozšiřující body pro pluginy (syntax highlighting, auto-completion, hover tipy a diagnostiku včetně zvýraznění na minimapě).

---

## 1. Architektura

| Vrstva | Soubory | Zodpovědnost |
| --- | --- | --- |
| `NetStar.Sdk` | `IDocument.cs`, `ILanguageProvider.cs` | Kontrakty pro dokument, `HighlightSpan`, `ISemanticHighlightProvider`, `ICompletionProvider`, `IDiagnosticProvider`, `ISignatureHelpProvider` a nový zpětně kompatibilní `IHoverProvider`. |
| `NetStar.Core` | `Editor/PieceTable.cs`, `Editor/TextDocument.cs`, `Editor/LanguageProviderRegistry.cs` | Textový buffer **Piece Table**, model dokumentu s monotónně rostoucí verzí a undo/redo, async načítání/ukládání souborů a registr jazykových providerů. |
| `NetStar.Core` | `Settings/UiSettingsService.cs` | Perzistentní nastavení písma editoru (`EditorFontFamily`, `EditorFontSize`) s událostí `EditorFontChanged`. |
| `NetStar.Avalonia` | `Controls/Editor/CodeEditorControl.cs` | Vlastní virtualizovaný renderer přes `DrawingContext` (vykresluje pouze viditelné řádky). |
| `NetStar.Avalonia` | `Controls/Editor/MinimapControl.cs` | Odzoomovaný scrollbar (minimapa) se vzorkováním pro velké soubory a zvýrazněním řádků s tipy/varováními/chybami. |
| `NetStar.Avalonia` | `Controls/Editor/EditorHostControl.axaml(.cs)` | Záložky otevřených dokumentů, propojení editoru s minimapou a zobrazení prázdného stavu. |

---

## 2. Optimalizace pro velké soubory

- **`PieceTable`**: Originální obsah souboru zůstává neměnný, veškeré úpravy se zapisují do append-only `StringBuilder` bufferu a skládají se přes seznam `Piece` úseků.
- **Line Index**: Začátky řádků se indexují pro vyhledávání `O(log N)` (`GetLineFromOffset`) a čtení `GetLine(lineIndex)` vrací pouze konkrétní řádek bez materializace celého dokumentu. Podporuje konce řádků `LF`, `CRLF` i `CR`.
- **Virtualizace renderingu**: `CodeEditorControl.Render` kreslí pouze řádky v rozsahu `FirstVisibleLine..LastVisibleLine`.
- **Vzorkování minimapy**: `MinimapControl` přizpůsobuje hustotu vykreslování výšce ovládacího prvku, takže i soubor se stovkami tisíc řádků se vykreslí v konstantním čase.

---

## 3. Rozšiřující body pro pluginy

V jádru editor zatím zobrazuje prostý text, ale rozhraní i vykreslovací vrstvy jsou připraveny pro pluginy:

- **Syntax highlighting**: `CodeEditorControl.SetHighlightSpans(int documentVersion, IReadOnlyList<HighlightSpan>? spans)` — přepisuje barvy textu podle tokenů `Token.*` z aktivního motivu. O dvouvrstvé řízení (Vrstva 0: `ISyntaxHighlightProvider` + Vrstva 1: asynchronní `ISemanticHighlightProvider` s debounce a `CancellationToken`) se stará `DocumentHighlighter` spolu s `HighlightSpanMerger`. Podrobnosti pro C# / Roslyn jsou v [csharp-highlighting.md](csharp-highlighting.md).
- **Diagnostika (chyby / varování / tipy)**: `CodeEditorControl.SetDiagnostics(int documentVersion, IReadOnlyList<DiagnosticItem>? diagnostics)` — podtrhne problémové úseky v textu a automaticky odešle značky řádků do `MinimapControl.SetLineMarkers(...)`, kde se zobrazí jako barevné pruhy (`Token.Diagnostic.Error`, `Token.Diagnostic.Warning`, `Token.Diagnostic.Info`).
- **Auto-completion**: `CodeEditorControl.SetCompletionItems(IReadOnlyList<CompletionItem>? items)` a `HideCompletion()` — vykreslí plovoucí popup u kurzoru ve stylu shadcn motivu.
- **Hover tipy / nápověda**: `IHoverProvider` v `NetStar.Sdk` + `CodeEditorControl.ShowHoverTip(string? text, Point position)` / `HideHoverTip()`.

Pluginy se registrují přes `IPluginContext.RegisterLanguageProvider(...)` do `LanguageProviderRegistry`.

---

## 4. Přizpůsobení písma

V okně **Editor → Preferences** (komponenta `CustomizationPanel`) je dostupná sekce **EDITOR — PÍSMO**:

- výběr rodiny písma (preferovaná monospace písma + nainstalovaná systémová písma),
- nastavení velikosti písma v rozsahu `8–32 pt`,
- tlačítko pro obnovení výchozího písma (`JetBrains Mono`, `13 pt`).

Změna se projeví okamžitě bez restartu (přepočet metrik řádku a šířky znaku v `CodeEditorControl`) a ukládá se do `ui-settings.json`.

---

## 5. Dokování jednotlivých dokumentů

Když máš otevřených více dokumentů, můžeš libovolný dokument přesunout do vlastní dokovací zóny (`Left`, `Right`, `Bottom` nebo `Floating`):

- Klikni pravým tlačítkem na záložku dokumentu nebo na tlačítko `⋮` v záložce v `EditorHostControl` a vyber **Dokovat vlevo**, **Dokovat vpravo**, **Dokovat dole** nebo **Plovoucí okno**.
- Dokument se přesune jako dynamický panel s prefixem `doc:` (`DockLayoutService.DocumentPanelPrefix`), zachová svůj `TextDocument` i vlastní minimapu a je možné jej dále přesouvat mezi zónami.
- V menu `⋯` hlavičky dokovaného dokumentu lze vybrat **Vrátit do editoru**, případně jej tlačítkem `×` zavřít. Dynamické panely `doc:` se neukládají do `dock-layout.json`.
