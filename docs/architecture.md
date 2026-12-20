# Architektura NetStar IDE

NetStar odděluje **Hosta (jádro)**, **SDK (kontrakty)** a **Pluginy (rozšíření)**. Jádro nesmí obsahovat logiku specifickou pro konkrétní programovací jazyk.

## Projekty ve Solution

| Projekt | Umístění | Závislosti | Účel |
|---|---|---|---|
| `NetStar.Sdk` | `src/NetStar.Sdk/` | žádné | Rozhraní, DTO a kontrakty (`IPlugin`, `IIdeCommand`, `IDocument`, `ILanguageProvider`, `IPluginCache`). |
| `NetStar.Core` | `src/NetStar.Core/` | `NetStar.Sdk` | Jádro: `PluginLoadContext`, `PluginLoader`, `CommandService`, `CacheService`. |
| `NetStar.Avalonia` | `src/NetStar.Avalonia/` | `NetStar.Core`, `NetStar.Sdk` | UI vrstva (např. `IdeCommandAdapter : ICommand`). |
| `NetStar.Desktop` | `src/NetStar.Desktop/` | `NetStar.Avalonia`, `NetStar.Core`, `NetStar.Sdk` | Vstupní bod aplikace; kopíruje výstupy vestavěných pluginů do `plugins/`. |
| `NetStar.Plugin.CSharp` | `plugins/NetStar.Plugin.CSharp/` | pouze `NetStar.Sdk` | Vestavěný plugin pro podporu C# (připraveno pro Roslyn `AdhocWorkspace`). |
| `NetStar.Packager` | `tools/NetStar.Packager/` | žádné | CLI nástroj pro zabalení složky pluginu do `.nspkg` (ZIP). |

## Izolace pluginů

Každý plugin je načítán do vlastního `AssemblyLoadContext` (`isCollectible: true`) pomocí `AssemblyDependencyResolver`.

- V `PluginLoadContext.Load` se pro `assemblyName.Name == "NetStar.Sdk"` vrací `null`, aby se typy z SDK sdílely s výchozím kontextem Hosta.
- `NetStar.Desktop.csproj` referencuje vestavěné pluginy s `ReferenceOutputAssembly="false"` a po sestavení kopíruje jejich výstup do `bin/<Configuration>/<tfm>/plugins/<PluginProjectName>/`.
- `manifest.json` se v pluginu kopíruje vlastním MSBuild targetem `CopyPluginManifest` (`AfterTargets="Build"`), aby se nepřenášel do hlavního `bin/` Hosta.
