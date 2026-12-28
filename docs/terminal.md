# Integrated Terminal

NetStar IDE includes a full-featured dockable terminal in the bottom zone (`DockZone.Bottom`), rendered directly via `DrawingContext` (no input `TextBox`), supporting `16 / 256 / TrueColor` ANSI colors, direct PTY input, alternate screen mode (`vim`, `less`, `htop`), and multiple concurrent terminal tabs.

## Architecture

1. **`NetStar.Core`**
   - [PtyProcess.cs](../src/NetStar.Core/Terminal/PtyProcess.cs): on Linux and macOS, creates a real controlling PTY through an isolated `python3` `pty.openpty()` helper (avoiding `fork()` hazards inside the multi-threaded CoreCLR runtime) with `TERM=xterm-256color`, `COLORTERM=truecolor`, and binary framing for raw data and live resize (`TIOCSWINSZ`). On Windows (or when `python3` is unavailable), falls back to redirected streams.
   - [TerminalScreenBuffer.cs](../src/NetStar.Core/Terminal/TerminalScreenBuffer.cs): thread-safe VT100 / xterm-256color screen emulator with a scrollback buffer (5,000 lines), alternate screen (`DECSET 47/1047/1049`), bracketed paste mode (`2004`), application cursor keys (`1`), mouse tracking modes (`1000`/`1002`/`1003` + SGR `1006`), OSC titles (`0`/`2`), OSC 52 clipboard writes (`ClipboardWriteRequested`, queries ignored), SGR color parsing (`30-37`/`40-47`/`90-97`/`100-107`, `38;5;n`, `38;2;r;g;b`), and text attributes (`Bold`, `Dim`, `Italic`, `Underline`, `Inverse`, `Strikethrough`).
   - [TerminalSession.cs](../src/NetStar.Core/Terminal/TerminalSession.cs): connects `PtyProcess` and `TerminalScreenBuffer`, decodes UTF-8 streams (including split multi-byte characters), and raises `ScreenChanged`, `TitleChanged`, `ClipboardWriteRequested`, and `Exited`.
   - Registered in `DockLayoutService` under `DockLayoutService.TerminalPanelId` (`"terminal"`).

2. **`NetStar.Avalonia`**
   - [TerminalViewControl.cs](../src/NetStar.Avalonia/Controls/TerminalViewControl.cs): custom canvas renderer without a `TextBox`.
     - Implements `ICustomHitTest` so every pixel accepts pointer focus and drag selection.
     - Direct PTY keyboard input (`OnTextInput` + `OnKeyDown`): `Ctrl+A..Z`, arrow keys, `Tab`, `Home`/`End`, `Insert`/`Delete`, `PageUp`/`PageDown`, `F1..F12`, and `Alt+<key>`.
     - Mouse drag text selection, OSC 52 clipboard writes from PTY applications, `Ctrl+Shift+C` copy, and `Ctrl+Shift+V` paste (with bracketed paste support). Standalone terminal selection does not auto-copy on release; TUI apps with mouse tracking receive pointer events directly and can write to the clipboard via OSC 52.
     - Scrollback via mouse wheel (including fractional touchpad deltas), interactive theme-aware overlay scrollbar (click track or drag thumb), or `Shift+PageUp` / `Shift+PageDown`. When mouse tracking is enabled (`DECSET 1000`/`1002`/`1003`), pointer press, drag/motion (per `1002`/`1003`), release, and wheel events are forwarded as xterm mouse sequences (SGR `1006` or legacy X10; hold `Shift` to bypass and use native selection / scrollback). In alternate screen mode without mouse tracking (`less`, `man`, `git log`, `vim`, `htop`), mouse wheel events are forwarded as Up/Down arrow keys to the PTY.
     - Automatic `(rows, cols)` recalculation and `TIOCSWINSZ` resize on layout or font changes (shrinking the primary screen preserves overflow lines above the cursor in scrollback).
     - Base background, foreground, cursor, and selection use `{DynamicResource Editor.*}` theme tokens.
   - [TerminalControl.axaml](../src/NetStar.Avalonia/Controls/TerminalControl.axaml) / [TerminalControl.axaml.cs](../src/NetStar.Avalonia/Controls/TerminalControl.axaml.cs): supports multiple concurrent terminal tabs (`+` to open a new instance, `×` to close a tab), each with its own independent PTY session and scrollback, plus **Clear** and **Restart** buttons.

## Controls
- Open / close: **View → Terminal** or `Ctrl+OemTilde` (`` Ctrl+` ``).
- Copy / paste: `Ctrl+Shift+C` / `Ctrl+Shift+V`.
- Scrollback: mouse wheel or `Shift+PageUp` / `Shift+PageDown`.

## Tests
- `tests/NetStar.Tests/TerminalScreenBufferTests.cs`
- `tests/NetStar.Tests/TerminalSessionTests.cs`
