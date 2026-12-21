# AGENTS.md — NetStar IDE

Tento dokument definuje architekturu, závazná pravidla a vývojové postupy pro repozitář **NetStar** (modulární IDE v C# / .NET a Avalonia UI). Každý zásah do kódu se musí řídit těmito principy.

---

## 1. Přehled projektu a architektura

NetStar je navržen s důrazem na **absolutní kontrolu nad jádrem** a čisté oddělení **Hosta (jádra)**, **SDK (kontraktů)** a **Pluginů (rozšíření)**. Jádro nesmí obsahovat logiku specifickou pro konkrétní programovací jazyk.

### Struktura Solution
```text
NetStar.sln
├── src/
│   ├── NetStar.Sdk/                 # Pouze rozhraní, DTO a kontrakty (bez těžkých závislostí)
│   ├── NetStar.Core/                # Jádro: TextBuffer, DocumentModel, CommandService, VFS, PluginLoader, CacheService
│   ├── NetStar.Avalonia/            # UI Host: Avalonia Views, EditorControl (rendering), KeybindingEngine
│   └── NetStar.Desktop/             # Entry point (Program.cs), spouští Host a načítá pluginy
│
├── plugins/                         # Vestavěné pluginy (každý je samostatný Class Library projekt)
│   └── NetStar.Plugin.CSharp/       # C# integrace přes Roslyn (AdhocWorkspace)
│       ├── manifest.json            # Metadata pluginu (Id, Name, Version, EntryAssembly)
│       └── ...
│
├── tools/
│   └── NetStar.Packager/            # CLI / MSBuild nástroj pro balení pluginů do ZIP archivu (.nspkg)
│
└── docs/                            # Markdown dokumentace projektu pro vývojáře
```

### Pravidla závislostí
- **`NetStar.Sdk`**: Nesmí referencovat žádné jiné projekty z `src/` ani `plugins/`. Nesmí tahat těžké balíčky (např. Avalonia, Roslyn).
- **`NetStar.Core`**: Referencuje pouze `NetStar.Sdk`. Nesmí referencovat `NetStar.Avalonia` ani žádný plugin.
- **`NetStar.Avalonia`**: Referencuje `NetStar.Core` a `NetStar.Sdk`.
- **`plugins/*`**: Referencují **výhradně** `NetStar.Sdk` (nikdy `NetStar.Core` ani `NetStar.Avalonia`).

---

## 2. Systém pluginů a izolace závislostí

- Pluginy implementují rozhraní `IPlugin` z `NetStar.Sdk` (`Id`, `Name`, `Version`, `Initialize(IPluginContext)`, `Shutdown()`).
- Jádro načítá každý plugin do izolovaného **`AssemblyLoadContext`** (`isCollectible: true`) pomocí `AssemblyDependencyResolver`.
- **Kritické pravidlo**: `NetStar.Sdk.dll` se nesmí načítat duplicitně z adresáře pluginu. V `PluginLoadContext.Load` musí pro `assemblyName.Name == "NetStar.Sdk"` metoda vrátit `null`, aby se typy sdílely z výchozího kontextu Hosta.
- Pluginy se v runtime načítají ze složky `plugins/{pluginId}/` obsahující `manifest.json`, vstupní `.dll`, `.deps.json` a všechny závislosti pluginu.

### Build a ladění (Debug vs. Distribuce)
- **Debug / Vývoj v jednom Solution**: V `NetStar.Desktop.csproj` jsou pluginy referencovány přes `ProjectReference` s `ReferenceOutputAssembly="false"`, aby nekontaminovaly hlavní `bin/`. MSBuild `AfterBuild` target kopíruje výstup pluginu do `src/NetStar.Desktop/bin/$(Configuration)/<tfm>/plugins/$(MSBuildProjectName)/`.
- **Distribuce**: Pluginy se balí jako standardní ZIP archiv s vlastní koncovkou (např. `.nspkg`), který obsahuje `manifest.json`, `.dll`, `.deps.json` a závislosti. Při instalaci se archiv rozbalí do uživatelské složky pluginů.

---

## 3. Příkazy a klávesové zkratky

Systém odděluje **definici akce**, **klávesovou zkratku** a **kontext spuštění (`When`)**:

- Akce se v `NetStar.Sdk` registrují jako `IIdeCommand` (`Id`, `Title`, `DefaultKeyGesture`, `Context`, `CanExecute`, `ExecuteAsync`).
- Nepoužívej přímo `System.Windows.Input.ICommand` jako hlavní kontrakt v SDK. Pro vazbu na Avalonia XAML (menu/toolbary) použij v UI vrstvě adapter `IdeCommandAdapter : ICommand`.
- `KeybindingService` v jádře:
  - Načítá výchozí mapování z registrovaných `IIdeCommand.DefaultKeyGesture`.
  - Aplikuje uživatelské přepisy z `keybindings.json` (podpora dvoustupňových zkratek / chords, např. `Ctrl+K, Ctrl+D`, a podmínek `when`).
  - V Avalonia UI zachytává vstupy ve fázi `RoutingStrategies.Tunnel`.

---

## 4. Textový model, rendering a jazykoví provideři

- **Textový buffer**: Nepoužívej pro reprezentaci dokumentu prostý `string`. Používej **Piece Table** nebo **Rope** s monotónně rostoucí `Version` (`int`) u každého dokumentu.
- **Vrstvený Highlighting**:
  - *Vrstva 0 (Base)*: Základní rychlý lexer v jádře pro okamžitou odezvu při psaní.
  - *Vrstva 1 (Override)*: `ISemanticHighlightProvider` z jazykového pluginu (`ILanguageProvider`). Výsledné `HighlightSpan`y přepisují základní barvy sémantickými.
- **Jazyková rozhraní v `NetStar.Sdk`**: `ILanguageProvider` definuje `LanguageId`, `FileExtensions` a volitelné providery: `ISemanticHighlightProvider`, `ICompletionProvider`, `IDiagnosticProvider`, `ISignatureHelpProvider`.

---

## 5. Integrace C# (Roslyn `AdhocWorkspace`)

- `NetStar.Plugin.CSharp` spravuje vlastní `AdhocWorkspace`.
- **Synchronizace**: Plugin reaguje na události jádra (`DocumentOpened`, `DocumentChanged`, `DocumentClosed`) a aktualizuje pouze změněný dokument přes `_workspace.CurrentSolution.WithDocumentText(documentId, newSourceText)` a `_workspace.TryApplyChanges(newSolution)`.
- **Asynchronnost a výkon**:
  - Nikdy nespouštěj Roslyn analýzu synchronně na UI vlákně.
  - Používej debounce a `CancellationTokenSource` (při novém stisku klávesy zruš předchozí běžící analýzu).
  - Před aplikací výsledků (diagnostika, semantic highlighting) do UI vždy ověř `result.DocumentVersion == currentDocument.Version` a teprve poté aktualizuj UI přes `Dispatcher.UIThread.Post(...)`.

---

## 6. Cachování (`.ns/cache/`)

Uživatelská data a cache řešení jsou uloženy v kořeni otevřeného řešení pod složkou `.ns/`:

```text
<KořenŘešení>/.ns/
├── workspace.json                 # Nastavení editoru (klávesové zkratky, layout)
└── cache/
    └── {pluginId}/                # Izolovaný prostor přidělený přes IPluginCache
```

### Pravidla pro `ICacheService` a `IPluginCache`
- Jádro nezná interní formát dat pluginu; poskytuje pouze `IPluginCache` (`CacheDirectory`, `WriteAsync`, `ReadAsync`, `ClearAsync`).
- **Dvouúrovňový model v Roslyn pluginu**:
  1. **In-Memory**: O inkrementální přepočet `SyntaxTree` při psaní se stará sám Roslyn.
  2. **Disk (`.ns/cache/netstar.plugin.csharp/`)**: Ukládej pouze lehké, serializovatelné projekce (např. hash tabulku souborů s `XxHash64`, index symbolů pro rychlý GoTo a poslední diagnostiku). Neukládej celé Roslyn `Compilation` ani `SemanticModel` objekty.
- **Invalidace**:
  - *Úplná invalidace (Full Reset)*: Řídí se porovnáním **Solution Fingerprint** v `manifest.json` (zahrnuje verzi schématu cache, verzi .NET SDK/Roslynu, obsah `.sln`, `.csproj`, `Directory.Build.props`, `Directory.Packages.props` a `project.assets.json`).
  - *Inkrementální invalidace*: Změna uvnitř `.cs` souboru invaliduje a přepočítá pouze záznam daného `DocumentId` na základě změny `XxHash64` obsahu.
- **Manuální vyčištění**: Jádro registruje příkaz `netstar.cache.clearAndReload`, který zruší běžící analýzu, vymaže obsah `.ns/cache/` přes `ClearAsync()` a vyvolá event `CacheInvalidated`, na který pluginy reagují zahazením workspace a novou úvodní analýzou.

---

## 7. UI Design System (shadcn) a podpora motivů (Themes)

Uživatelské rozhraní v `NetStar.Avalonia` se vizuálně a strukturálně řídí principy design systému **shadcn/ui** a musí od začátku podporovat přepínání a načítání vlastních barevných motivů (themes) ze souborů.

### Principy shadcn v Avalonia UI
- **Sémantické tokeny místo konkrétních barev**: V XAML šablonách, stylech i vlastním renderingu (`EditorControl`) je **zakázáno** používat natvrdo zapsané hex barvy nebo `Brushes.*`. Vždy používej sémantické klíče přes `{DynamicResource ...}`, aby šlo motiv přepnout za běhu bez restartu aplikace.
- **Konzistentní komponenty a tvarosloví**: Preferuj čistý, minimalistický vzhled (jasná hierarchie přes kontrasty povrchů a tenké ohraničení `border` místo těžkých stínů), jednotné zaoblení (`radius`), konzistentní stavy (`hover`, `focus`, `active`, `disabled`) a sdílené styly v `NetStar.Avalonia/Styles/` a `NetStar.Avalonia/Controls/`.
- **Pravidlo pro tlačítka (Button alignment & height)**:
  - V XAML i v code-behind u tlačítek **vždy** zajišťuj `VerticalContentAlignment="Center"` (a u krátkých/ikonových tlačítek i `HorizontalContentAlignment="Center"`), aby text nesedal k horní hraně.
  - Nenastavuj zbytečně nízkou pevnou `Height` (např. `22–24px`), která se bije s paddingem stylů `Button.primary` / `Button.secondary` / `Button.ghost`; raději použij `MinHeight` a přiměřený vertikální `Padding`.
  - V `:disabled` stavu nesmí `ghost` tlačítko spadnout do výchozího šedého Fluent pozadí — musí si zachovat průhledné pozadí a tlumený `Foreground`/`Opacity`.
- **Oddělení vzhledu od logiky**: Komponenty nesmí obsahovat vlastní paletu ani předpokládat konkrétní motiv (např. vždy tmavý).

### Rozdělení odpovědností (architektura motivů)
- **`NetStar.Sdk`**: Minimalistické kontrakty bez závislosti na Avalonia (např. `ThemeDefinition` s metadaty `Id`, `Name`, `Base` a slovníky barev; volitelně `IThemeService` s událostí `ThemeChanged`, pokud potřebuje plugin číst aktivní motiv).
- **`NetStar.Core`**: `ThemeService` zajišťuje:
  1. Vyhledávání motivů ze zabudovaných zdrojů i z uživatelských složek (`<KořenŘešení>/.ns/themes/` a globální složka aplikace).
  2. Načítání a validaci JSON souborů (`System.Text.Json`), případně podporu dědičnosti přes pole `base` (`"dark"` / `"light"`), aby vlastní motiv nemusel přepisovat každý token.
  3. Bezpečný fallback — chybějící nebo neplatný token se automaticky doplní z výchozího základního motivu (nevyvolá pád aplikace).
  4. Persistenci vybraného motivu v `.ns/workspace.json` a registraci příkazu pro přepnutí / reload motivu (např. `theme.select`, `theme.reload`).
- **`NetStar.Avalonia`**: Adapter (např. `AvaloniaThemeApplier`) reaguje na `ThemeChanged`, převádí barevné tokeny na Avalonia `Color` / `SolidColorBrush` a aktualizuje centrální `ResourceDictionary` připojený k `Application.Current.Resources`.
  - Pro vlastní vykreslování v `EditorControl` udržuje cache `IBrush` / `IPen`, která se při `ThemeChanged` invaliduje a vyvolá překreslení (`InvalidateVisual()`).

### Formát souboru motivu (JSON)
Motivy se ukládají jako čitelné JSON soubory (např. `my-theme.json`), oddělující tokeny **UI (shadcn)**, **editoru** a **zvýrazňování syntaxe** (mapované na `HighlightSpan.Classification`):

```json
{
  "id": "netstar.dark-zinc",
  "name": "Dark Zinc",
  "base": "dark",
  "colors": {
    "background": "#09090B",
    "foreground": "#FAFAFA",
    "card": "#09090B",
    "cardForeground": "#FAFAFA",
    "popover": "#09090B",
    "popoverForeground": "#FAFAFA",
    "primary": "#FAFAFA",
    "primaryForeground": "#18181B",
    "secondary": "#27272A",
    "secondaryForeground": "#FAFAFA",
    "muted": "#27272A",
    "mutedForeground": "#A1A1AA",
    "accent": "#27272A",
    "accentForeground": "#FAFAFA",
    "destructive": "#7F1D1D",
    "destructiveForeground": "#FAFAFA",
    "border": "#27272A",
    "input": "#27272A",
    "ring": "#D4D4D8"
  },
  "editor": {
    "background": "#09090B",
    "foreground": "#E4E4E7",
    "lineHighlight": "#18181B",
    "selection": "#27272A",
    "gutterForeground": "#71717A",
    "cursor": "#FAFAFA"
  },
  "tokens": {
    "syntax.keyword": "#C084FC",
    "syntax.type": "#60A5FA",
    "syntax.method": "#FACC15",
    "syntax.string": "#4ADE80",
    "syntax.number": "#FB923C",
    "syntax.comment": "#71717A",
    "diagnostic.error": "#EF4444",
    "diagnostic.warning": "#F59E0B",
    "diagnostic.info": "#38BDF8"
  }
}
```

### Pravidla pro rozšiřování tokenů
- Základní sada klíčů v `colors` kopíruje konvenci **shadcn/ui** (`background`, `foreground`, `card`, `popover`, `primary`, `secondary`, `muted`, `accent`, `destructive`, `border`, `input`, `ring` včetně `*Foreground` párů).
- Nové tokeny pro editor nebo sémantické zvýrazňování přidávej s prefixem (`editor.*`, `syntax.*`, `diagnostic.*`) a vždy jim definuj výchozí hodnotu v obou základních motivech (`dark` i `light`).
- Změnu motivu i případné chyby při parsování neplatného souboru (fallback na základní motiv) pokryj unit testy.

---

## 8. Pokyny pro změny v kódu (Checklist pro agenty)

1. Při přidávání nové funkce pro pluginy nejprve definuj kontrakt v `NetStar.Sdk` a teprve poté implementaci v `NetStar.Core` / `plugins/*`.
2. Udržuj `NetStar.Sdk` minimalistické a zpětně kompatibilní.
3. Všechny dlouhotrvající operace (I/O, Roslyn analýza, indexace) musí být asynchronní a přijímat `CancellationToken`.
4. Při úpravě `.csproj` souborů pluginů zachovej MSBuild copy targety do `plugins/` složky Hosta.
5. Všechny nové akce registruj jako `IIdeCommand` s unikátním ID ve formátu `<oblast>.<akce>` (např. `editor.formatDocument`, `netstar.cache.clearAndReload`).
6. Každou novou funkcionalitu, kontrakt v SDK nebo významnou změnu chování zdokumentuj v Markdown souborech ve složce `docs/` **v angličtině** tak, aby byla srozumitelná pro ostatní vývojáře (včetně případného aktualizování [docs/README.md](docs/README.md)).
7. Každou nově implementovanou logiku (např. práci s textovým bufferem, načítání pluginů, cachování nebo Roslyn analyzér) pokryj automatizovanými testy.
8. V UI dodržuj design systém **shadcn** a používej výhradně sémantické theme tokeny přes `{DynamicResource ...}` (žádné natvrdo zapsané barvy).
