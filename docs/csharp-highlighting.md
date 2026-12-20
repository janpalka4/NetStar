# C# syntax highlighting a Roslyn analýza řešení

Plugin `NetStar.Plugin.CSharp` poskytuje dvouvrstvé zvýrazňování syntaxe pro soubory `.cs` a asynchronní Roslyn analýzu celého řešení s diskovým cachováním, aniž by zavlekl jazykově specifickou logiku do jádra (`NetStar.Core` ani `NetStar.Avalonia`).

---

## 1. Kontrakty v `NetStar.Sdk`

- **`ISyntaxHighlightProvider`** (volitelná vlastnost `ILanguageProvider.SyntaxHighlightProvider => null`):
  - Synchronní rychlý lexer (**Vrstva 0**) pro okamžitou odezvu při otevření souboru a při každém stisku klávesy.
- **`ISemanticHighlightProvider`** (`ILanguageProvider.SemanticHighlightProvider`):
  - Asynchronní analyzér (**Vrstva 1**), který běží mimo UI vlákno s debounce (`120 ms`) a `CancellationTokenSource`.
  - Vrací `SemanticHighlightResult(DocumentVersion, Spans)`; před aplikací do UI se ověřuje `result.DocumentVersion == currentDocument.Version`.
  - Událost `HighlightsInvalidated` umožní otevřeným editorům okamžitě obnovit barvy po dokončení analýzy řešení.
- **`IBackgroundTaskService`** (`IPluginContext.Tasks`):
  - Umožňuje pluginům hlásit běžící úlohy (`BackgroundTaskInfo` s `Title`, `Detail`, `Completed`, `Total`) do stavového řádku IDE.
- **`IWorkspaceContext`** (`IPluginContext.Workspace`):
  - Informuje pluginy o otevření/zavření kořenové složky řešení (`RootPath`, `WorkspaceOpened`, `WorkspaceClosed`).
- **`HighlightClassifications`**:
  - `syntax.keyword`, `syntax.type`, `syntax.method`, `syntax.string`, `syntax.number`, `syntax.comment`.

---

## 2. Slučování vrstev a služby v `NetStar.Core`

- **`HighlightSpanMerger`**: normalizuje rozsahy a slučuje Vrstvu 0 s Vrstvou 1 (sémantické spany mají přednost).
- **`BackgroundTaskService`**: thread-safe registr úloh zobrazovaných v pravé části stavového řádku.
- **`WorkspaceContext`**: drží aktivní `RootPath` a vyvolává `WorkspaceOpened` / `WorkspaceClosed`.
- **`CacheService`**: ukládá data do `<KořenŘešení>/.ns/cache/{pluginId}/` a podporuje dynamické přepnutí kořene (`SetSolutionRoot`).
- **`ClearCacheCommand`** (`netstar.cache.clearAndReload`): smaže `.ns/cache/` a vyvolá `CacheInvalidated`, na což C# plugin reaguje vyčištěním `AdhocWorkspace` a novou analýzou.

---

## 3. Implementace v `NetStar.Plugin.CSharp`

| Třída | Účel |
| --- | --- |
| `CSharpSyntaxHighlighter` | Rychlý lexer (Vrstva 0) bez Roslynu pro okamžité zvýraznění klíčových slov, řetězců, znaků, čísel a komentářů. |
| `CSharpWorkspaceService` | Spravuje Roslyn `AdhocWorkspace`, načítá základní BCL reference z `TRUSTED_PLATFORM_ASSEMBLIES`, synchronizuje soubory ze disku i otevřené dokumenty podle ID/cesty a verze. |
| `CSharpAnalysisCache` | Disková cache v `.ns/cache/netstar.plugin.csharp/manifest.json`. Používá `XxHash64` pro **Solution Fingerprint** (úplná invalidace při změně `.sln`/`.csproj`/props/assets/verze Roslynu) i pro inkrementální invalidaci jednotlivých `.cs` souborů. |
| `CSharpSolutionAnalyzer` | Asynchronně analyzuje `.cs` soubory v řešení, hlásí průběh do `IBackgroundTaskService` (task `netstar.plugin.csharp.analysis`), ukládá cache a po dokončení zapne `EnableSemanticClassification` a vyvolá `HighlightsInvalidated`. |
| `CSharpSemanticHighlightProvider` | Roslyn provider (Vrstva 1). Během inicializace zvýrazňuje běžné tokeny; po dokončení analýzy řešení rozšíří zvýraznění o třídy/structy/rozhraní/recordy/enumy/delegáty/typové parametry (`syntax.type`) a metody/konstruktory/lokální funkce/volání (`syntax.method`). |
| `CSharpCompletionProvider` | Roslyn auto-completion (`SemanticModel.LookupSymbols` bez závislosti na MEF/Features) nad sdíleným `CSharpWorkspaceService`. Podporuje členy po `.` (např. `Console.Wr`), lokální metody/proměnné, typy (včetně implicit usings) i běžná klíčová slova; řadí shody podle prefixu. |
| `CSharpDiagnosticProvider` | Roslyn `IDiagnosticProvider` pro průběžné zvýrazňování chyb a varování během psaní. Syntaktické chyby hlásí okamžitě; sémantické chyby (`EnableSemanticDiagnostics`) zapíná `CSharpSolutionAnalyzer` po dokončení analýzy řešení. |

---

## 4. Stavový řádek a editor (`NetStar.Avalonia`)

- **`MainWindow`**: v pravé části spodního stavového řádku zobrazuje aktivní úlohu na pozadí (`BackgroundTaskPanel`: indikační tečka, text `Roslyn · X/Y (soubor.cs)` a progress bar) pomocí `{DynamicResource ...}` tokenů.
- **`DocumentHighlighter`**: kromě reakce na změny textu naslouchá i na `ISemanticHighlightProvider.HighlightsInvalidated` a průběžně (debounced, s `CancellationTokenSource` a kontrolou `DocumentVersion`) volá `IDiagnosticProvider`. Během psaní posouvá předchozí diagnostická podtržení, aby neposkakovala.
- **`CodeEditorControl`**: vykresluje chyby (`Error`) a varování (`Warning`) jako vlnovku (`StreamGeometry`) a informace (`Info`) jako tečkovanou linku pomocí `{DynamicResource Token.Diagnostic.*}` tokenů, aktualizuje značky na minimapě a při najetí myší zobrazuje tooltip se zprávami diagnostik (`Id: Message`).
- **`DocumentCompletionController`**: vyvolává `ICompletionProvider` na pozadí s `CancellationTokenSource` (okamžitě při `Ctrl+Space` nebo `.`, s krátkým debounce při psaní). V `CodeEditorControl` funguje navigace `↑`/`↓`, potvrzení `Enter`/`Tab` (nahradí prefix před kurzorem), zavření `Esc` i zobrazení typu položky (`Detail`).
