# Průzkumník řešení (Solution Explorer)

NetStar poskytuje výchozí souborový průzkumník, který je navržený tak, aby ho bylo možné **plně přepsat pluginem** (např. průzkumníkem pro `.NET` řešení).

## Architektura a přepisování přes pluginy

- **`NetStar.Sdk`**:
  - `ExplorerNode` — uzel stromu (`Id`, `Name`, `FullPath`, `IsDirectory`, `IconKey`, `HasChildren`).
  - `IExplorerProvider` — kontrakt poskytovatele stromu s vlastnostmi `Id`, `DisplayName`, `Priority` a metodami `CanHandle(rootPath)`, `GetRootsAsync(...)`, `GetChildrenAsync(...)`.
  - `IPluginContext.RegisterExplorerProvider(IExplorerProvider provider)` — způsob registrace vlastního průzkumníka z pluginu.
- **`NetStar.Core`**:
  - `FileSystemExplorerProvider` — výchozí průzkumník souborů s prioritou `0`. Zobrazuje složky před soubory (abecedně), přeskakuje `.git` a mapuje přípony souborů na sémantické `IconKey` (`folder`, `file.csharp`, `file.solution`, `file.project`, `file.json`, `file.markdown`, `file.config`, `file`).
  - `ExplorerService` — spravuje registrované providery a přes `ResolveProvider(rootPath)` vybírá providera s nejvyšší `Priority`, pro kterého platí `CanHandle(rootPath) == true`.
- **`NetStar.Avalonia`**:
  - `SolutionExplorerControl` — `TreeView` s lazy načítáním potomků, obnovením přes událost `ProvidersChanged` a živou aktualizací ikon při změně motivu (`ThemeChanged`).

## Jak přepsat výchozí průzkumník v pluginu

```csharp
public void Initialize(IPluginContext context)
{
    context.RegisterExplorerProvider(new DotNetSolutionExplorerProvider());
}
```

Stačí implementovat `IExplorerProvider` s `Priority > 0` (např. `100`) a v `CanHandle(rootPath)` ověřit přítomnost `.sln` / `.slnx` / `.csproj`. `ExplorerService` automaticky přepne průzkumník bez zásahu do jádra.

## Automatická aktualizace (File Watching)

Průzkumník se aktualizuje automaticky pomocí volitelného rozhraní `IExplorerChangeNotifier` v `NetStar.Sdk`:

- `FileSystemExplorerProvider` implementuje `IExplorerChangeNotifier` přes `FileSystemExplorerWatcher` (obal nad `FileSystemWatcher` s debounce `150 ms`).
- Sledují se události `Created`, `Deleted`, `Renamed` a `Error`; změny uvnitř `.git` se ignorují.
- `SolutionExplorerControl` obnovuje pouze dotčený rozbalený adresář (při změně více složek současně provede plný refresh), přičemž **zachovává rozbalené větve** stromu.
- Vlastní pluginový průzkumník může volitelně implementovat `IExplorerChangeNotifier`, aby rovněž podporoval automatické aktualizace.

## Přizpůsobení ikon přes motiv (Theme)

V JSON souboru motivu lze upravit jak **barvu ikon** (sekce `tokens`), tak jejich **vektorový tvar** (sekce `icons`, formát SVG path):

```json
{
  "tokens": {
    "icon.folder": "#A1A1AA",
    "icon.folderOpen": "#FAFAFA",
    "icon.file.csharp": "#C084FC"
  },
  "icons": {
    "folder": "M3 7a2 2 0 0 1 2-2h4l2 2h8a2 2 0 0 1 2 2v8a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2z",
    "file.csharp": "M6 2h8l5 5v13a2 2 0 0 1-2 2H6a2 2 0 0 1-2-2V4a2 2 0 0 1 2-2z M14 2v6h5"
  }
}
```

Chybějící nebo prázdné záznamy se automaticky doplní z výchozího motivu (`dark` / `light`).
