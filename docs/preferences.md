# Preferences Window and Tab Organization

The **Preferences** dialog (`PreferencesWindow`) hosts `CustomizationPanel` in a resizable window (`520×480`, minimum `460×400`) scaled live by `UiScaleHost`. Because `CustomizationPanel` is also reused inside `WelcomeWindow`, all settings remain grouped into a consistent tabbed layout with independent scrolling per tab.

---

## Tab Structure

Settings are organized by **scope of impact** rather than internal storage layer:

| Tab | Scope | Current Settings |
|---|---|---|
| **Appearance** | Whole-IDE look, accessibility, and localization | Language, Theme, UI Scale (`75%–200%`, quick `−`/`+`/Reset) |
| **Editor** | Text buffer display, typography, and editing behavior | Editor Font, Font Size (`8–32 pt`, Reset), Indentation (Tabs / Spaces), Show Indentation Whitespace, Word Wrap |

---

## Guidelines for Adding New Settings

When introducing new user-facing preferences, assign them to the tab matching their scope:

1. **Appearance** — Anything that changes global UI chrome, colors, icons, density, scaling, or language.
2. **Editor** — Anything that affects code viewing/editing (caret, minimap, line numbers, inlay hints, ligatures, formatting on save, code lens).
3. **Future tabs** (create only when at least 2–3 related settings exist):
   - **Keybindings** — Custom shortcuts, chord overrides, and preset maps (`keybindings.json`).
   - **Debugging** — Just My Code default, exception filters, stepping behavior, inline values.
   - **Terminal** — Shell executable, terminal font, scrollback size.
   - **Plugins** — Installed plugin management, enable/disable toggles, and plugin-contributed settings.

---

## UI & Theme Rules

- Each tab wraps its content in a `ScrollViewer` with `HorizontalScrollBarVisibility="Disabled"`, `VerticalScrollBarVisibility="Auto"`, and `AllowAutoHide="True"` so high UI scale values (`140%+`) never clip controls or leave a permanent scrollbar track.
- Tab styles (`TabControl.prefs-tabs`) bind exclusively to semantic shadcn theme tokens (`Theme.MutedForeground`, `Theme.Foreground`, `Theme.Accent`, `Theme.Secondary`, `Theme.SecondaryForeground`) for seamless dark/light switching.
- Keep the **Close** button pinned in the bottom footer row of `PreferencesWindow` outside the scrollable tab content.
