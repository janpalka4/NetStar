# Integrated Terminal

NetStar IDE includes a full-featured dockable terminal in the bottom zone (`DockZone.Bottom`), rendered directly via `DrawingContext` (no input `TextBox`), supporting `16 / 256 / TrueColor` ANSI colors, direct PTY input, alternate screen mode (`vim`, `less`, `htop`), and multiple concurrent terminal tabs.

## Architecture

1. **`NetStar.Core`**
   - [PtyProcess.cs](../src/NetStar.Core/Terminal/PtyProcess.cs): on Linux and macOS, creates a real controlling PTY through an isolated `python3` `pty.openpty()` helper (avoiding `fork()` hazards inside the multi-threaded CoreCLR runtime) with `TERM=xterm-256color`, `COLORTERM=truecolor`, and binary framing for raw data and live resize (`TIOCSWINSZ`). On Windows (or when `python3` is unavailable), falls back to redirected streams.
   - [TerminalScreenBuffer.cs](../src/NetStar.Core/Terminal/TerminalScreenBuffer.cs): thread-safe VT100 / xterm-256color screen emulator with a scrollback buffer (5,000 lines), alternate screen (`DECSET 47/1047/1049`), bracketed paste mode (`2004`), application cursor keys (`1`), OSC titles, SGR color parsing (`30-37`/`40-47`/`90-97`/`100-107`, `38;5;n`, `38;2;r;g;b`), and text attributes (`Bold`, `Dim`, `Italic`, `Underline`, `Inverse`, `Strikethrough`).
   - [TerminalSession.cs](../src/NetStar.Core/Terminal/TerminalSession.cs): connects `PtyProcess` and `TerminalScreenBuffer`, decodes UTF-8 streams (including split multi-byte characters), and raises `ScreenChanged`, `TitleChanged`, and `Exited`.
   - Registered in `DockLayoutService` under `DockLayoutService.TerminalPanelId` (`"terminal"`).

2. **`NetStar.Avalonia`**
   - [TerminalViewControl.cs](../src/NetStar.Avalonia/Controls/TerminalViewControl.cs): custom canvas renderer without a `TextBox`.
     - Implements `ICustomHitTest` so every pixel accepts pointer focus and drag selection.
     - Direct PTY keyboard input (`OnTextInput` + `OnKeyDown`): `Ctrl+A..Z`, arrow keys, `Tab`, `Home`/`End`, `Insert`/`Delete`, `PageUp`/`PageDown`, `F1..F12`, and `Alt+<key>`.
     - Mouse drag text selection, `Ctrl+Shift+C` copy, and `Ctrl+Shift+V` paste (with bracketed paste support).
     - Scrollback via mouse wheel or `Shift+PageUp` / `Shift+PageDown`.
     - Automatic `(rows, cols)` recalculation and `TIOCSWINSZ` resize on layout or font changes.
     - Base background, foreground, cursor, and selection use `{DynamicResource Editor.*}` theme tokens.
   - [TerminalControl.axaml](../src/NetStar.Avalonia/Controls/TerminalControl.axaml) / [TerminalControl.axaml.cs](../src/NetStar.Avalonia/Controls/TerminalControl.axaml.cs): supports multiple concurrent terminal tabs (`+` to open a new instance, `×` to close a tab), each with its own independent PTY session and scrollback, plus **Clear** and **Restart** buttons.

## Controls
- Open / close: **View → Terminal** or `Ctrl+OemTilde` (`` Ctrl+` ``).
- Copy / paste: `Ctrl+Shift+C` / `Ctrl+Shift+V`.
- Scrollback: mouse wheel or `Shift+PageUp` / `Shift+PageDown`.

## Tests
- `tests/NetStar.Tests/TerminalScreenBufferTests.cs`
- `tests/NetStar.Tests/TerminalSessionTests.cs`
