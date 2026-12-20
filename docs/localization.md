# Localization (i18n)

NetStar includes a lightweight localization system with **runtime language switching without restart**. Built-in languages:

- **English (`en`)** — default and fallback dictionary,
- **Czech (`cs`, also accepts the `cz` alias)**.

---

## 1. Architecture

| Layer | Files | Responsibility |
| --- | --- | --- |
| `NetStar.Sdk` | `ILocalizationService.cs`, `IPlugin.cs` | `ILocalizationService` contract, `LanguageOption`, and backwards-compatible `IPluginContext.Localization` property. |
| `NetStar.Core` | `Localization/BuiltInLocalizations.cs`, `Localization/LocalizationService.cs` | Built-in `en` and `cs` dictionaries, code normalization (`cz` → `cs`), loading custom JSON packs, and safe fallback to `en`. |
| `NetStar.Core` | `Settings/UiSettingsService.cs` | Persistence of the selected language (`Language`) in `ui-settings.json`. |
| `NetStar.Avalonia` | `Localization/Loc.cs`, `Controls/CustomizationPanel.axaml(.cs)` | Key lookup (`Loc.Get`, `Loc.Format`), `Loc.LanguageChanged` event, and language selector in **Customization / Preferences**. |

---

## 2. Custom JSON Localization Files

Custom `*.json` files can be placed in `<AppData>/NetStar/locales/`:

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

- Missing keys automatically fall back to the English (`en`) dictionary.
- If a key does not exist in `en` either, the key itself is returned.
- Invalid JSON files are safely ignored without crashing the application.

---

## 3. Runtime Language Switching

In **Editor → Preferences** (`CustomizationPanel`), the **LANGUAGE** dropdown sits at the top. Changing the language:

1. Immediately raises `LanguageChanged`.
2. Updates menus, status bar, editor/dock tabs, terminal chrome, and preferences UI.
3. Saves the selected language code to `ui-settings.json`.
