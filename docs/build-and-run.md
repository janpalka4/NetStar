# Build, Run, and `launchSettings.json`

NetStar IDE provides a language-agnostic architecture for building, running applications, and managing launch profiles (inspired by Rider), including support for `Properties/launchSettings.json` via the C# / .NET plugin.

## Architecture

1. **`NetStar.Sdk`** ([ILaunchProvider.cs](../src/NetStar.Sdk/ILaunchProvider.cs))
   - `LaunchState`: `Idle`, `Building`, `Running`.
   - `LaunchOutputLine(string Text, bool IsError)`: a single output line from a build or running process.
   - `LaunchProfile`: serializable DTO describing a profile (`Id`, `Name`, `ProjectName`, `ProjectPath`, `CommandName`, `ExecutablePath`, `CommandLineArgs`, `WorkingDirectory`, `ApplicationUrls`, `LaunchBrowser`, `LaunchUrl`, `EnvironmentVariables`, `SourceFilePath`, `IsFromLaunchSettings`).
   - `ILaunchProvider`: contract for discovering profiles (`DiscoverProfilesAsync`), building (`BuildAsync`), running (`RunAsync`), and stopping (`StopAsync`).
   - `IPluginContext.RegisterLaunchProvider(ILaunchProvider provider)`: backwards-compatible default method for registering a provider from a plugin.

2. **`NetStar.Core`** ([LaunchService.cs](../src/NetStar.Core/Launch/LaunchService.cs), [LaunchCommands.cs](../src/NetStar.Core/Launch/LaunchCommands.cs))
   - `LaunchService` resolves the highest-priority `ILaunchProvider` for the opened solution root, manages profiles, transitions states `Idle -> Building -> Running -> Idle`, and streams output via `OutputReceived`.
   - The active profile ID is persisted in `<SolutionRoot>/.ns/workspace.json` under `selectedLaunchProfile` (without overwriting other fields).
   - Registered `IIdeCommand` commands:
     - `build.solution` (`Ctrl+Shift+B`)
     - `run.start` (`F5`) — builds first and runs the selected profile only if the build succeeds
     - `run.stop` (`Shift+F5`)

3. **`NetStar.Plugin.CSharp`** ([LaunchSettingsParser.cs](../plugins/NetStar.Plugin.CSharp/LaunchSettingsParser.cs), [DotNetLaunchProvider.cs](../plugins/NetStar.Plugin.CSharp/DotNetLaunchProvider.cs))
   - `LaunchSettingsParser` parses `Properties/launchSettings.json` with support for comments (`//`, `/* */`) and trailing commas.
   - Supported profile fields: `commandName` (`Project`, `Executable`), `executablePath`, `commandLineArgs`, `workingDirectory`, `applicationUrl` (split on `;`), `launchBrowser`, `launchUrl`, and `environmentVariables` (including numeric/boolean values).
   - `DotNetLaunchProvider`:
     - Discovers `.sln` / `.csproj` files (skipping `bin`, `obj`, `.git`, `.ns`, `.vs`, `.idea`, `node_modules`).
     - Loads all profiles from `Properties/launchSettings.json` when present.
     - Synthesizes a default project profile for runnable projects (`OutputType` = `Exe`/`WinExe`, or Web/Worker/Blazor SDK) without `launchSettings.json`.
     - For `Project` profiles, runs `dotnet run --project "<csproj>" --no-build --no-launch-profile` and explicitly applies `environmentVariables`, `ASPNETCORE_URLS` (from `applicationUrl` if not overridden), `workingDirectory`, and `commandLineArgs`.
     - On `StopAsync`, terminates the entire process tree.

4. **`NetStar.Avalonia`** ([MainWindow.axaml](../src/NetStar.Avalonia/Views/MainWindow.axaml), [MainWindow.axaml.cs](../src/NetStar.Avalonia/Views/MainWindow.axaml.cs))
   - The top bar contains a launch profile selector (`ComboBox`), refresh button, **Build**, **Run**, and (while building/running) **Stop** buttons, plus a **Build** menu.
   - Styling uses semantic theme tokens exclusively (`{DynamicResource Theme.*}`, `{DynamicResource Token.Diagnostic.Error}`).
   - Build and runtime output streams live to the **Output** panel; saving `launchSettings.json` automatically refreshes profiles.
   - Any running process is stopped when the main window closes.

## Tests
- `tests/NetStar.Tests/LaunchSettingsParserTests.cs`
- `tests/NetStar.Tests/LaunchServiceTests.cs`
- `tests/NetStar.Tests/DotNetLaunchProviderTests.cs`
