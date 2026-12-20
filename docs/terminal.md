# Integrovaný terminál

NetStar IDE obsahuje plnohodnotný dokovatelný terminál v dolní zóně (`DockZone.Bottom`), vykreslovaný přímo přes `DrawingContext` (bez vstupního `TextBox`u), s podporou barev (`16 / 256 / TrueColor`), přímého vstupu do PTY a alternativní obrazovky (`vim`, `less`, `htop`).

## Architektura

1. **`NetStar.Core`**
   - [PtyProcess.cs](../src/NetStar.Core/Terminal/PtyProcess.cs): na Linux/macOS vytváří skutečný controlling PTY přes izolovaný `python3` `pty.openpty()` helper (vyhýbá se `fork()` kolizím uvnitř vícevláknového CoreCLR) s `TERM=xterm-256color`, `COLORTERM=truecolor` a binárním rámcováním dat a živého resize (`TIOCSWINSZ`). Na Windows (nebo bez `python3`) se použije fallback přes přesměrované proudy.
   - [TerminalScreenBuffer.cs](../src/NetStar.Core/Terminal/TerminalScreenBuffer.cs): thread-safe VT100 / xterm-256color emulátor obrazovky se scrollback bufferem (5 000 řádků), alternativní obrazovkou (`DECSET 47/1047/1049`), bracketed paste režimem (`2004`), application cursor keys (`1`), OSC titulky a parsováním SGR barev (`30-37`/`40-47`/`90-97`/`100-107`, `38;5;n`, `38;2;r;g;b`) i atributů (`Bold`, `Dim`, `Italic`, `Underline`, `Inverse`, `Strikethrough`).
   - [TerminalSession.cs](../src/NetStar.Core/Terminal/TerminalSession.cs): spojuje `PtyProcess` a `TerminalScreenBuffer`, dekóduje UTF-8 stream (včetně rozdělených vícebajtových znaků), vyvolává `ScreenChanged`, `TitleChanged` a `Exited`.
   - Panel je registrován v `DockLayoutService` pod `DockLayoutService.TerminalPanelId` (`"terminal"`).

2. **`NetStar.Avalonia`**
   - [TerminalViewControl.cs](../src/NetStar.Avalonia/Controls/TerminalViewControl.cs): vlastní renderer bez `TextBox`u.
     - Přímé psaní do PTY (`OnTextInput` + `OnKeyDown`): `Ctrl+A..Z`, šipky, `Tab`, `Home`/`End`, `Insert`/`Delete`, `PageUp`/`PageDown`, `F1..F12`, `Alt+<klávesa>`.
     - Výběr textu myší + `Ctrl+Shift+C` (kopírování) a `Ctrl+Shift+V` (vložení s podporou bracketed paste).
     - Scrollování historií kolečkem myši nebo `Shift+PageUp`/`Shift+PageDown`.
     - Automatický přepočet mřížky `(rows, cols)` při změně velikosti okna nebo písma a okamžité `TIOCSWINSZ` do PTY.
     - Výchozí pozadí, popředí, kurzor a výběr používají `{DynamicResource Editor.*}` theme tokeny.
   - [TerminalControl.axaml](../src/NetStar.Avalonia/Controls/TerminalControl.axaml) / [TerminalControl.axaml.cs](../src/NetStar.Avalonia/Controls/TerminalControl.axaml.cs): podporuje více souběžných instancí terminálu v záložkách (`+` pro nový terminál, `×` pro zavření záložky), každou s vlastní PTY relací a scrollbackem, a tlačítka **Clear** / **Restart**.

## Ovládání
- Otevření / zavření: **View → Terminal** nebo zkratka `Ctrl+OemTilde` (`` Ctrl+` ``).
- Kopírování / vložení: `Ctrl+Shift+C` / `Ctrl+Shift+V`.
- Scrollback: kolečko myši nebo `Shift+PageUp` / `Shift+PageDown`.

## Testy
- `tests/NetStar.Tests/TerminalScreenBufferTests.cs`
- `tests/NetStar.Tests/TerminalSessionTests.cs`
