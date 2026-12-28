# Output Panel

The Output panel displays timestamped build, run, debug, SQL, test, and IDE status logs using a dedicated, virtualized read-only control (`OutputLogControl`) backed by a bounded buffer (`OutputLogBuffer`).

## Architecture

- **`NetStar.Core/Terminal/OutputLogBuffer.cs`**: UI-independent log model.
  - Parses incoming messages with `AnsiTextParser` and splits multi-line payloads (`\r\n`, `\n`, `\r`) while preserving active ANSI SGR state across line breaks.
  - Prepends a `[HH:mm:ss] ` timestamp span on the first line of each appended entry.
  - Detects clickable HTTP(S) URLs, `file://` URIs, and `path:line:col` / `path(line,col)` references via `TerminalLinkDetector` and stores them as `OutputLogSpan` metadata with shifted offsets matching `PlainText`.
  - Enforces a maximum line count (`DefaultMaxLines = 10_000`) and reports how many oldest lines were trimmed so UI selection offsets remain aligned.
  - Extracts exact plain text (preserving `\n` line breaks and including link text) via `GetSelectedText(anchor, caret)` and `GetAllText()`.
- **`NetStar.Avalonia/Controls/OutputLogControl.cs`**: Custom `Control` rendered via `DrawingContext` and cached Avalonia `TextLayout` instances.
  - Uses LRU-bounded `TextLayout` caching (up to 256 layouts) for responsive scrolling and word wrapping on large logs.
  - Supports cross-line selection via click-and-drag, `Shift+Click`, double-click (word), and triple-click (line).
  - Supports keyboard shortcuts when focused: `Ctrl+C` (copy selection), `Ctrl+A` (select all), `Ctrl+Home` / `Ctrl+End`, `PageUp` / `PageDown`, and `Escape` (clear selection).
  - Distinguishes clean clicks from drag selections (4 px threshold) so clickable URLs and file paths work reliably without interfering with text selection.
  - Provides a right-click context menu (**Copy**, **Copy All**, **Select All**, **Clear**) and pairs with toolbar actions (**Open External Terminal**, **Copy All**, **Clear**).
  - Auto-scrolls to the bottom on new output when already near the tail, without interrupting users who scrolled up to inspect or copy earlier lines.
  - Resolves all colors dynamically from semantic theme tokens (`Theme.Background`, `Theme.Foreground`, `Theme.MutedForeground`, `Theme.Border`, `Editor.Selection` / `Theme.Accent`, `Token.Diagnostic.Error`, `Token.Syntax.Type`) and refreshes immediately on `IThemeService.ThemeChanged`.

## Testing

Unit tests covering timestamps, ANSI state persistence across newlines, link detection/offset shifting, single- and multi-line selection extraction (including reversed selection and link text), `GetAllText`/`Clear`, and the `MaxLines` cap live in `tests/NetStar.Tests/OutputLogBufferTests.cs`.
