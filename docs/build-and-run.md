# Build, spuštění a `launchSettings.json`

NetStar IDE poskytuje jazykově nezávislé rozhraní pro sestavení, spouštění aplikací a správu launch profilů (inspirované Riderem), včetně podpory pro `Properties/launchSettings.json` z C# / .NET pluginu.

## Architektura

1. **`NetStar.Sdk`** ([ILaunchProvider.cs](../src/NetStar.Sdk/ILaunchProvider.cs))
   - `LaunchState`: `Idle`, `Building`, `Running`.
   - `LaunchOutputLine(string Text, bool IsError)`: jedna řádka výstupu z buildu nebo běžícího procesu.
   - `LaunchProfile`: serializovatelný DTO popisující profil (`Id`, `Name`, `ProjectName`, `ProjectPath`, `CommandName`, `ExecutablePath`, `CommandLineArgs`, `WorkingDirectory`, `ApplicationUrls`, `LaunchBrowser`, `LaunchUrl`, `EnvironmentVariables`, `SourceFilePath`, `IsFromLaunchSettings`).
   - `ILaunchProvider`: kontrakt pro zjišťování profilů (`DiscoverProfilesAsync`), sestavení (`BuildAsync`), spuštění (`RunAsync`) a zastavení (`StopAsync`).
   - `IPluginContext.RegisterLaunchProvider(ILaunchProvider provider)`: zpětně kompatibilní výchozí metoda pro registraci provideru z pluginu.

2. **`NetStar.Core`** ([LaunchService.cs](../src/NetStar.Core/Launch/LaunchService.cs), [LaunchCommands.cs](../src/NetStar.Core/Launch/LaunchCommands.cs))
   - `LaunchService` vybírá `ILaunchProvider` s nejvyšší prioritou pro otevřenou složku řešení, spravuje seznam profilů, aktivní profil, stavy `Idle -> Building -> Running -> Idle` a streamuje výstup přes `OutputReceived`.
   - Aktivní profil se ukládá do `<KořenŘešení>/.ns/workspace.json` pod klíč `selectedLaunchProfile` (bez přepsání ostatních polí).
   - Registrované `IIdeCommand` příkazy:
     - `build.solution` (`Ctrl+Shift+B`)
     - `run.start` (`F5`) — nejprve provede build, teprve při úspěchu spustí vybraný profil
     - `run.stop` (`Shift+F5`)

3. **`NetStar.Plugin.CSharp`** ([LaunchSettingsParser.cs](../plugins/NetStar.Plugin.CSharp/LaunchSettingsParser.cs), [DotNetLaunchProvider.cs](../plugins/NetStar.Plugin.CSharp/DotNetLaunchProvider.cs))
   - `LaunchSettingsParser` parsuje `Properties/launchSettings.json` s podporou komentářů (`//`, `/* */`) a trailing commas.
   - Podporované položky profilu: `commandName` (`Project`, `Executable`), `executablePath`, `commandLineArgs`, `workingDirectory`, `applicationUrl` (rozděleno podle `;`), `launchBrowser`, `launchUrl`, `environmentVariables` (včetně číselných/bool hodnot).
   - `DotNetLaunchProvider`:
     - Detekuje `.sln` / `.csproj` soubory (přeskakuje `bin`, `obj`, `.git`, `.ns`, `.vs`, `.idea`, `node_modules`).
     - Pro projekty s `Properties/launchSettings.json` načte všechny definované profily.
     - Pro spustitelné projekty (`OutputType` = `Exe`/`WinExe` nebo Web/Worker/Blazor SDK) bez `launchSettings.json` syntetizuje výchozí profil projektu.
     - Při `RunAsync` pro `Project` spouští `dotnet run --project "<csproj>" --no-build --no-launch-profile` a explicitně předává `environmentVariables`, `ASPNETCORE_URLS` (z `applicationUrl`, pokud není přepsáno), `workingDirectory` a `commandLineArgs`.
     - Při `StopAsync` ukončí celý strom procesů.

4. **`NetStar.Avalonia`** ([MainWindow.axaml](../src/NetStar.Avalonia/Views/MainWindow.axaml), [MainWindow.axaml.cs](../src/NetStar.Avalonia/Views/MainWindow.axaml.cs))
   - Horní lišta obsahuje výběr launch profilu (`ComboBox`), tlačítko obnovení profilů, tlačítka **Build**, **Run** a (během buildu/běhu) **Stop** a menu **Build**.
   - Vzhled využívá výhradně sémantické theme tokeny (`{DynamicResource Theme.*}`, `{DynamicResource Token.Diagnostic.Error}`).
   - Výstup z buildu i běžícího procesu se živě zapisuje do panelu **Output**; při uložení souboru `launchSettings.json` v editoru se profily automaticky obnoví.
   - Při zavření hlavního okna se případný běžící proces ukončí.

## Testy
- `tests/NetStar.Tests/LaunchSettingsParserTests.cs`
- `tests/NetStar.Tests/LaunchServiceTests.cs`
- `tests/NetStar.Tests/DotNetLaunchProviderTests.cs`
