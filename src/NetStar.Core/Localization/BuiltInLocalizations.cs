using NetStar.Sdk;

namespace NetStar.Core.Localization;

public static class BuiltInLocalizations
{
    public const string EnglishCode = "en";
    public const string CzechCode = "cs";

    public static LanguageOption EnglishOption { get; } = new(EnglishCode, "English");
    public static LanguageOption CzechOption { get; } = new(CzechCode, "Čeština");

    public static IReadOnlyDictionary<string, string> English { get; } =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            // Common
            ["common.close"] = "Close",
            ["common.reset"] = "Reset",
            ["common.ready"] = "Ready",

            // Main Menu
            ["menu.file"] = "File",
            ["menu.file.openFolder"] = "Open Folder...",
            ["menu.file.closeFolder"] = "Close Folder",
            ["menu.file.exit"] = "Exit",
            ["menu.edit"] = "Edit",
            ["menu.edit.undo"] = "Undo",
            ["menu.edit.redo"] = "Redo",
            ["menu.edit.cut"] = "Cut",
            ["menu.edit.copy"] = "Copy",
            ["menu.edit.paste"] = "Paste",
            ["menu.view"] = "View",
            ["menu.view.explorer"] = "Solution Explorer",
            ["menu.view.output"] = "Output",
            ["menu.view.terminal"] = "Terminal",
            ["menu.view.properties"] = "Properties",
            ["menu.view.resetLayout"] = "Reset Window Layout",
            ["menu.editor"] = "Editor",
            ["menu.editor.preferences"] = "Preferences",
            ["menu.build"] = "Build",
            ["menu.build.solution"] = "Build Solution",
            ["menu.build.run"] = "Run",
            ["menu.build.stop"] = "Stop",
            ["menu.build.refreshProfiles"] = "Refresh Launch Profiles",

            // Launch / Build / Run
            ["launch.build"] = "Build",
            ["launch.run"] = "Run",
            ["launch.stop"] = "Stop",
            ["launch.buildTip"] = "Build solution (Ctrl+Shift+B)",
            ["launch.runTip"] = "Build and run selected profile (F5)",
            ["launch.stopTip"] = "Stop running process (Shift+F5)",
            ["launch.refreshTip"] = "Refresh launch profiles (Properties/launchSettings.json)",
            ["launch.noProfiles"] = "No launch profiles",
            ["status.building"] = "Building...",
            ["status.buildSucceeded"] = "Build succeeded.",
            ["status.buildFailed"] = "Build failed.",
            ["status.buildAndRun"] = "Building and starting '{0}'...",
            ["status.running"] = "Running: {0}",
            ["status.runCompleted"] = "Process '{0}' exited cleanly.",
            ["status.runStoppedOrFailed"] = "Process '{0}' stopped or failed.",
            ["status.processStopped"] = "Process stopped.",
            ["status.profilesRefreshed"] = "Launch profiles refreshed ({0}).",

            // Main Window / Status
            ["workspace.noSolution"] = "No solution open",
            ["workspace.opened"] = "Solution opened",
            ["workspace.created"] = "New project created",
            ["workspace.noCodeTitle"] = "Workspace without code",
            ["workspace.noCodeDetail"] = "Open a folder or file when you are ready.",
            ["workspace.loadedPlugins"] = "LOADED PLUGINS",
            ["workspace.noPlugins"] = "No plugins loaded.",
            ["workspace.activePlugins"] = "Active plugins",
            ["workspace.noActivePlugins"] = "No active plugins.",
            ["status.noCodeMode"] = "No-code mode",
            ["status.opened"] = "Opened: {0}",
            ["status.created"] = "Created: {0}",
            ["status.fileOpened"] = "Opened file: {0} ({1} lines)",
            ["status.fileSaved"] = "Saved: {0}",
            ["status.fileNoPath"] = "File has no path set.",
            ["status.openFileError"] = "Cannot open file: {0}",
            ["status.caretPosition"] = "{0}  |  Ln {1}, Col {2}  |  {3} lines",
            ["status.folderClosed"] = "Folder closed.",
            ["status.layoutReset"] = "Window layout reset to default.",
            ["status.ideReady"] = "NetStar IDE ready. Loaded plugins: {0}.",
            ["status.docDocked"] = "Document '{0}' docked to {1}.",
            ["status.docReturned"] = "Document '{0}' returned to main editor.",
            ["status.docClosed"] = "Closed docked document '{0}'.",

            // Preferences / Customization
            ["preferences.title"] = "Preferences",
            ["customization.title"] = "Customization",
            ["customization.language"] = "LANGUAGE",
            ["customization.theme"] = "THEME",
            ["customization.uiScale"] = "UI SCALE",
            ["customization.scaleDecreaseTip"] = "Decrease UI scale",
            ["customization.scaleIncreaseTip"] = "Increase UI scale",
            ["customization.scaleReset"] = "Reset (100 %)",
            ["customization.editorFont"] = "EDITOR — FONT",
            ["customization.editorFontSize"] = "FONT SIZE",
            ["customization.editorFontReset"] = "Reset editor font",

            // Editor & Docking
            ["editor.untitled"] = "Untitled",
            ["editor.dockLeft"] = "Dock Left",
            ["editor.dockRight"] = "Dock Right",
            ["editor.dockBottom"] = "Dock Bottom",
            ["editor.dockCenter"] = "Dock Center",
            ["editor.floatWindow"] = "Float Window",
            ["editor.returnToEditor"] = "Return to Editor",
            ["editor.closeDocument"] = "Close Document",
            ["editor.dockTip"] = "Dock document",
            ["dock.button"] = "Dock",
            ["dock.zone.left"] = "Left",
            ["dock.zone.right"] = "Right",
            ["dock.zone.top"] = "Top",
            ["dock.zone.bottom"] = "Bottom",
            ["dock.zone.center"] = "Center",
            ["dock.splitLeft"] = "Split Left",
            ["dock.splitRight"] = "Split Right",
            ["dock.splitTop"] = "Split Top",
            ["dock.splitBottom"] = "Split Bottom",
            ["dock.hidePanel"] = "Hide Panel",
            ["panel.explorer"] = "Solution Explorer",
            ["panel.workspace"] = "Editor",
            ["panel.output"] = "Output",
            ["panel.terminal"] = "Terminal",
            ["panel.properties"] = "Properties",

            // Terminal
            ["terminal.clear"] = "Clear",
            ["terminal.restart"] = "Restart",
            ["terminal.newTab"] = "New terminal",
            ["terminal.closeTab"] = "Close terminal",
            ["terminal.tabTitle"] = "{0} #{1}",
            ["terminal.inputPlaceholder"] = "Enter command (Enter to run, ↑/↓ history, Ctrl+L clear)...",
            ["terminal.started"] = "Started {0} in {1}",
            ["terminal.startError"] = "Failed to start terminal: {0}",
            ["terminal.exited"] = "Shell exited (code {0}). Press Enter or Restart to start a new session.",

            // Explorer
            ["explorer.header"] = "FILE EXPLORER",
            ["explorer.refreshTip"] = "Refresh",
            ["explorer.empty"] = "No folder is open.",

            // Dialogs
            ["dialog.openFolderTitle"] = "Select project or solution folder",
            ["dialog.selectLocationTitle"] = "Select target folder",

            // Splash Window
            ["splash.subtitle"] = "Modular IDE for .NET and Avalonia",
            ["splash.initializing"] = "Initializing core and extension modules...",
            ["splash.starting"] = "Starting...",
            ["splash.pluginLoadError"] = "Error loading plugins: {0}",

            // Welcome Window
            ["welcome.title"] = "NetStar IDE — Welcome",
            ["welcome.recentHeader"] = "RECENT PROJECTS",
            ["welcome.emptyRecent"] = "No recent projects yet.",
            ["welcome.pluginsCount"] = "Plugins: {0}",
            ["welcome.customize"] = "Customize",
            ["welcome.heading"] = "Get started with NetStar",
            ["welcome.subtitle"] = "Open an existing solution, create a new project, or continue without code.",
            ["welcome.openTitle"] = "Open project or solution",
            ["welcome.openDesc"] = "Select a folder or solution file (.sln) from disk.",
            ["welcome.createTitle"] = "Create new project / solution",
            ["welcome.createDesc"] = "Start a new project or empty solution from a template.",
            ["welcome.noCodeTitle"] = "Continue without code",
            ["welcome.noCodeDesc"] = "Open the IDE without a loaded solution or project.",
            ["welcome.createHeader"] = "New project / solution",
            ["welcome.nameLabel"] = "Name",
            ["welcome.nameWatermark"] = "e.g. MyAwesomeApp",
            ["welcome.locationLabel"] = "Location",
            ["welcome.browse"] = "Browse...",
            ["welcome.templateLabel"] = "Template",
            ["welcome.template.console"] = "Console Application (C#)",
            ["welcome.template.library"] = "Class Library (C#)",
            ["welcome.template.empty"] = "Empty Solution",
            ["welcome.back"] = "Back",
            ["welcome.createButton"] = "Create",
            ["welcome.footerTip"] = "Tip: You can change the theme anytime using semantic tokens in .ns/themes/",
            ["welcome.error.nameRequired"] = "Enter a project or solution name.",
            ["welcome.error.locationRequired"] = "Select a target folder.",
            ["welcome.error.createFailed"] = "Failed to create folder: {0}"
        };

    public static IReadOnlyDictionary<string, string> Czech { get; } =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            // Common
            ["common.close"] = "Zavřít",
            ["common.reset"] = "Obnovit",
            ["common.ready"] = "Připraveno",

            // Main Menu
            ["menu.file"] = "Soubor",
            ["menu.file.openFolder"] = "Otevřít složku...",
            ["menu.file.closeFolder"] = "Zavřít složku",
            ["menu.file.exit"] = "Konec",
            ["menu.edit"] = "Úpravy",
            ["menu.edit.undo"] = "Zpět",
            ["menu.edit.redo"] = "Znovu",
            ["menu.edit.cut"] = "Vyjmout",
            ["menu.edit.copy"] = "Kopírovat",
            ["menu.edit.paste"] = "Vložit",
            ["menu.view"] = "Zobrazení",
            ["menu.view.explorer"] = "Průzkumník řešení",
            ["menu.view.output"] = "Výstup",
            ["menu.view.terminal"] = "Terminál",
            ["menu.view.properties"] = "Vlastnosti",
            ["menu.view.resetLayout"] = "Obnovit rozložení oken",
            ["menu.editor"] = "Editor",
            ["menu.editor.preferences"] = "Nastavení",
            ["menu.build"] = "Sestavení",
            ["menu.build.solution"] = "Sestavit řešení",
            ["menu.build.run"] = "Spustit",
            ["menu.build.stop"] = "Zastavit",
            ["menu.build.refreshProfiles"] = "Obnovit launch profily",

            // Launch / Build / Run
            ["launch.build"] = "Sestavit",
            ["launch.run"] = "Spustit",
            ["launch.stop"] = "Zastavit",
            ["launch.buildTip"] = "Sestavit řešení (Ctrl+Shift+B)",
            ["launch.runTip"] = "Sestavit a spustit vybraný profil (F5)",
            ["launch.stopTip"] = "Zastavit běžící proces (Shift+F5)",
            ["launch.refreshTip"] = "Obnovit launch profily (Properties/launchSettings.json)",
            ["launch.noProfiles"] = "Žádné launch profily",
            ["status.building"] = "Probíhá sestavení...",
            ["status.buildSucceeded"] = "Sestavení proběhlo úspěšně.",
            ["status.buildFailed"] = "Sestavení selhalo.",
            ["status.buildAndRun"] = "Sestavuji a spouštím '{0}'...",
            ["status.running"] = "Běží: {0}",
            ["status.runCompleted"] = "Proces '{0}' skončil úspěšně.",
            ["status.runStoppedOrFailed"] = "Proces '{0}' byl zastaven nebo selhal.",
            ["status.processStopped"] = "Proces zastaven.",
            ["status.profilesRefreshed"] = "Launch profily obnoveny ({0}).",

            // Main Window / Status
            ["workspace.noSolution"] = "Bez otevřeného řešení",
            ["workspace.opened"] = "Řešení otevřeno",
            ["workspace.created"] = "Nový projekt vytvořen",
            ["workspace.noCodeTitle"] = "Pracovní prostor bez kódu",
            ["workspace.noCodeDetail"] = "Otevři složku nebo soubor, až budeš připraven.",
            ["workspace.loadedPlugins"] = "NAČTENÉ PLUGINY",
            ["workspace.noPlugins"] = "Žádné pluginy nebyly načteny.",
            ["workspace.activePlugins"] = "Aktivní pluginy",
            ["workspace.noActivePlugins"] = "Žádné aktivní pluginy.",
            ["status.noCodeMode"] = "Režim bez kódu",
            ["status.opened"] = "Otevřeno: {0}",
            ["status.created"] = "Vytvořeno: {0}",
            ["status.fileOpened"] = "Otevřen soubor: {0} ({1} řádků)",
            ["status.fileSaved"] = "Uloženo: {0}",
            ["status.fileNoPath"] = "Soubor nemá nastavenou cestu.",
            ["status.openFileError"] = "Nelze otevřít soubor: {0}",
            ["status.caretPosition"] = "{0}  |  Řádek {1}, Sloupec {2}  |  {3} řádků",
            ["status.folderClosed"] = "Složka zavřena.",
            ["status.layoutReset"] = "Rozložení oken obnoveno na výchozí.",
            ["status.ideReady"] = "NetStar IDE připraveno. Načteno pluginů: {0}.",
            ["status.docDocked"] = "Dokument '{0}' dokován do zóny {1}.",
            ["status.docReturned"] = "Dokument '{0}' vrácen do hlavního editoru.",
            ["status.docClosed"] = "Zavřen dokovaný dokument '{0}'.",

            // Preferences / Customization
            ["preferences.title"] = "Nastavení",
            ["customization.title"] = "Přizpůsobení",
            ["customization.language"] = "JAZYK",
            ["customization.theme"] = "MOTIV",
            ["customization.uiScale"] = "MĚŘÍTKO UI",
            ["customization.scaleDecreaseTip"] = "Zmenšit UI",
            ["customization.scaleIncreaseTip"] = "Zvětšit UI",
            ["customization.scaleReset"] = "Obnovit (100 %)",
            ["customization.editorFont"] = "EDITOR — PÍSMO",
            ["customization.editorFontSize"] = "VELIKOST PÍSMA",
            ["customization.editorFontReset"] = "Obnovit písmo editoru",

            // Editor & Docking
            ["editor.untitled"] = "Bez názvu",
            ["editor.dockLeft"] = "Dokovat vlevo",
            ["editor.dockRight"] = "Dokovat vpravo",
            ["editor.dockBottom"] = "Dokovat dole",
            ["editor.dockCenter"] = "Dokovat uprostřed",
            ["editor.floatWindow"] = "Plovoucí okno",
            ["editor.returnToEditor"] = "Vrátit do editoru",
            ["editor.closeDocument"] = "Zavřít dokument",
            ["editor.dockTip"] = "Dokovat dokument",
            ["dock.button"] = "Dokovat",
            ["dock.zone.left"] = "Vlevo",
            ["dock.zone.right"] = "Vpravo",
            ["dock.zone.top"] = "Nahoře",
            ["dock.zone.bottom"] = "Dole",
            ["dock.zone.center"] = "Uprostřed",
            ["dock.splitLeft"] = "Rozdělit vlevo",
            ["dock.splitRight"] = "Rozdělit vpravo",
            ["dock.splitTop"] = "Rozdělit nahoru",
            ["dock.splitBottom"] = "Rozdělit dolů",
            ["dock.hidePanel"] = "Skrýt panel",
            ["panel.explorer"] = "Průzkumník řešení",
            ["panel.workspace"] = "Editor",
            ["panel.output"] = "Výstup",
            ["panel.terminal"] = "Terminál",
            ["panel.properties"] = "Vlastnosti",

            // Terminal
            ["terminal.clear"] = "Vymazat",
            ["terminal.restart"] = "Restartovat",
            ["terminal.newTab"] = "Nový terminál",
            ["terminal.closeTab"] = "Zavřít terminál",
            ["terminal.tabTitle"] = "{0} #{1}",
            ["terminal.inputPlaceholder"] = "Zadej příkaz (Enter spustit, ↑/↓ historie, Ctrl+L vymazat)...",
            ["terminal.started"] = "Spuštěno {0} v {1}",
            ["terminal.startError"] = "Nepodařilo se spustit terminál: {0}",
            ["terminal.exited"] = "Shell ukončen (kód {0}). Stiskni Enter nebo Restartovat pro novou relaci.",

            // Explorer
            ["explorer.header"] = "PRŮZKUMNÍK SOUBORŮ",
            ["explorer.refreshTip"] = "Obnovit",
            ["explorer.empty"] = "Žádná složka není otevřena.",

            // Dialogs
            ["dialog.openFolderTitle"] = "Vybrat složku projektu nebo řešení",
            ["dialog.selectLocationTitle"] = "Vybrat cílovou složku",

            // Splash Window
            ["splash.subtitle"] = "Modulární vývojové prostředí pro .NET a Avalonia",
            ["splash.initializing"] = "Inicializace jádra a rozšiřujících modulů...",
            ["splash.starting"] = "Spouštění...",
            ["splash.pluginLoadError"] = "Chyba při načítání pluginů: {0}",

            // Welcome Window
            ["welcome.title"] = "NetStar IDE — Vítejte",
            ["welcome.recentHeader"] = "NEDÁVNÉ PROJEKTY",
            ["welcome.emptyRecent"] = "Zatím žádné otevřené projekty.",
            ["welcome.pluginsCount"] = "Pluginy: {0}",
            ["welcome.customize"] = "Přizpůsobení",
            ["welcome.heading"] = "Začít s NetStar",
            ["welcome.subtitle"] = "Otevři existující řešení, vytvoř nový projekt nebo pokračuj bez kódu.",
            ["welcome.openTitle"] = "Otevřít projekt nebo řešení",
            ["welcome.openDesc"] = "Vybrat složku nebo soubor řešení (.sln) z disku.",
            ["welcome.createTitle"] = "Vytvořit nový projekt / řešení",
            ["welcome.createDesc"] = "Založit nový projekt nebo prázdné řešení ze šablony.",
            ["welcome.noCodeTitle"] = "Pokračovat bez kódu",
            ["welcome.noCodeDesc"] = "Otevřít prostředí bez načteného řešení nebo projektu.",
            ["welcome.createHeader"] = "Nový projekt / řešení",
            ["welcome.nameLabel"] = "Název",
            ["welcome.nameWatermark"] = "Např. MyAwesomeApp",
            ["welcome.locationLabel"] = "Umístění",
            ["welcome.browse"] = "Procházet...",
            ["welcome.templateLabel"] = "Šablona",
            ["welcome.template.console"] = "Konzolová aplikace (C#)",
            ["welcome.template.library"] = "Knihovna tříd (C#)",
            ["welcome.template.empty"] = "Prázdné řešení",
            ["welcome.back"] = "Zpět",
            ["welcome.createButton"] = "Vytvořit",
            ["welcome.footerTip"] = "Tip: Motiv lze kdykoli změnit pomocí sémantických tokenů v .ns/themes/",
            ["welcome.error.nameRequired"] = "Zadej název projektu nebo řešení.",
            ["welcome.error.locationRequired"] = "Vyber cílovou složku.",
            ["welcome.error.createFailed"] = "Nepodařilo se vytvořit složku: {0}"
        };

    public static string NormalizeCode(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return EnglishCode;
        }

        var trimmed = code.Trim().ToLowerInvariant();
        return trimmed switch
        {
            "cz" or "cs" or "cs-cz" => CzechCode,
            "en" or "en-us" or "en-gb" => EnglishCode,
            _ => trimmed
        };
    }
}
