# .NET Profiler Plugin (`NetStar.Plugin.DotNetProfiler`)

A standalone plugin built on `NetStar.Sdk` and `IUiService` for lightweight cross-platform .NET process profiling without coupling heavy diagnostics dependencies into `NetStar.Plugin.CSharp`.

## Behavior
- **Automatic Panel Visibility**: The `.NET Profiler` dock panel starts hidden (`DefaultVisible = false`), **automatically opens** whenever profiling starts, and **automatically hides** when profiling stops (manually or when the target process exits).
- **Live Metrics**: Samples CPU %, peak CPU %, Working Set MB, peak Working Set MB, Private Memory MB, OS thread count, and handle count every 500 ms.
- **Optional `dotnet-trace` Capture**: When `dotnet-trace` is available on `PATH`, the plugin also records a `.nettrace` file into `<workspace>/.ns/profiles/`.

## Commands & Menu Items
Registered under **Debug**:
- `profiler.start` — **Start .NET Profiler (IDE Process)**
- `profiler.attach` — **Attach .NET Profiler (PID…)**
- `profiler.stop` — **Stop .NET Profiler**
