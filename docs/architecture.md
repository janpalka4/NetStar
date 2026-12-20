# NetStar IDE Architecture

NetStar cleanly separates the **Host (core)**, **SDK (contracts)**, and **Plugins (extensions)**. The core must never contain logic specific to a particular programming language.

## Projects in the Solution

| Project | Location | Dependencies | Purpose |
|---|---|---|---|
| `NetStar.Sdk` | `src/NetStar.Sdk/` | none | Interfaces, DTOs, and contracts (`IPlugin`, `IIdeCommand`, `IDocument`, `ILanguageProvider`, `IPluginCache`, `ILaunchProvider`). |
| `NetStar.Core` | `src/NetStar.Core/` | `NetStar.Sdk` | Core services: `PluginLoadContext`, `PluginLoader`, `CommandService`, `CacheService`, `LaunchService`, `DockLayoutService`, `TerminalSession`. |
| `NetStar.Avalonia` | `src/NetStar.Avalonia/` | `NetStar.Core`, `NetStar.Sdk` | UI layer (e.g., `IdeCommandAdapter : ICommand`, views, custom editor, docking host, terminal view). |
| `NetStar.Desktop` | `src/NetStar.Desktop/` | `NetStar.Avalonia`, `NetStar.Core`, `NetStar.Sdk` | Application entry point; copies built-in plugin outputs into `plugins/`. |
| `NetStar.Plugin.CSharp` | `plugins/NetStar.Plugin.CSharp/` | `NetStar.Sdk` only | Built-in C# support plugin (Roslyn `AdhocWorkspace`, diagnostics, completion, launch provider). |
| `NetStar.Packager` | `tools/NetStar.Packager/` | none | CLI tool for packaging a plugin folder into an `.nspkg` (ZIP) archive. |

## Plugin Isolation

Each plugin is loaded into its own collectible `AssemblyLoadContext` (`isCollectible: true`) using `AssemblyDependencyResolver`.

- In `PluginLoadContext.Load`, returning `null` for `assemblyName.Name == "NetStar.Sdk"` ensures SDK types are shared with the Host's default context.
- `NetStar.Desktop.csproj` references built-in plugins with `ReferenceOutputAssembly="false"` and copies their outputs after build into `bin/<Configuration>/<tfm>/plugins/<PluginProjectName>/`.
- `manifest.json` is copied inside the plugin by a custom `CopyPluginManifest` MSBuild target (`AfterTargets="Build"`) so it does not pollute the Host's root `bin/` directory.
