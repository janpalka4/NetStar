# Lokalizace (i18n)

NetStar obsahuje lehký lokalizační systém s přepínáním jazyka **za běhu bez restartu**. Ve výchozím nastavení jsou vestavěny jazyky:

- **English (`en`)** — výchozí a zároveň fallback slovník,
- **Čeština (`cs`, akceptuje i alias `cz`)**.

---

## 1. Architektura

| Vrstva | Soubory | Zodpovědnost |
| --- | --- | --- |
| `NetStar.Sdk` | `ILocalizationService.cs`, `IPlugin.cs` | Kontrakt `ILocalizationService`, `LanguageOption` a zpětně kompatibilní vlastnost `IPluginContext.Localization`. |
| `NetStar.Core` | `Localization/BuiltInLocalizations.cs`, `Localization/LocalizationService.cs` | Vestavěné slovníky `en` a `cs`, normalizace kódů (`cz` → `cs`), načítání uživatelských JSON balíčků a bezpečný fallback na `en`. |
| `NetStar.Core` | `Settings/UiSettingsService.cs` | Perzistence zvoleného jazyka (`Language`) v `ui-settings.json`. |
| `NetStar.Avalonia` | `Localization/Loc.cs`, `Controls/CustomizationPanel.axaml(.cs)` | Přístup ke klíčům (`Loc.Get`, `Loc.Format`), událost `Loc.LanguageChanged` a výběr jazyka v panelu **Přizpůsobení / Preferences**. |

---

## 2. Uživatelské JSON lokalizační soubory

Do složky `<AppData>/NetStar/locales/` lze přidávat vlastní soubory `*.json`:

```json
{
  "code": "de",
  "name": "Deutsch",
  "strings": {
    "menu.file": "Datei",
    "menu.edit": "Bearbeiten"
  }
}
```

- Chybějící klíče se automaticky doplní z anglického slovníku (`en`).
- Pokud klíč neexistuje ani v `en`, vrátí se samotný klíč.
- Neplatný JSON soubor se bezpečně ignoruje bez pádu aplikace.

---

## 3. Přepnutí jazyka za běhu

V okně **Editor → Preferences** (komponenta `CustomizationPanel`) je v horní části rozbalovací seznam **LANGUAGE / JAZYK**. Změna jazyka:

1. Okamžitě vyvolá `LanguageChanged`.
2. Aktualizuje menu, stavový řádek, záložky/akce dokování editoru a okno nastavení.
3. Uloží zvolený kód do `ui-settings.json`.
