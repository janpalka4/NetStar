# C# Debugging, Stack Trace Explorer, and Call Hierarchy

NetStar IDE provides a modular, language-agnostic debugging stack in `NetStar.Sdk` and `NetStar.Core`, paired with a C# / .NET backend in `NetStar.Plugin.CSharp` built on the **Debug Adapter Protocol (DAP)** and **`netcoredbg`** (MIT-licensed).

---

## Architecture

| Layer | Key Types | Responsibility |
|---|---|---|
| `NetStar.Sdk` | `IDebugAdapterProvider`, `IDebugSession`, `BreakpointSpec`, `FunctionBreakpointSpec`, `ICallHierarchyProvider` | Minimal, backwards-compatible contracts with zero UI/Roslyn dependencies. |
| `NetStar.Core` | `DebugService`, `BreakpointStore`, `WatchStore`, `StackTraceParser`, `DebugCommands` | Session state machine, live breakpoint synchronization, `.ns/debug.json` persistence, stack trace parsing, and `IIdeCommand` definitions. |
| `NetStar.Plugin.CSharp` | `DapTransport`, `NetCoreDbgLocator`, `NetCoreDbgAdapterProvider`, `NetCoreDbgSession`, `DotNetProcessLister`, `CSharpCallHierarchyProvider` | DAP framing over stdio, `netcoredbg` lifecycle management, process listing for attach, and static Roslyn call hierarchy analysis. |
| `NetStar.Avalonia` | `CodeEditorControl` (gutter & execution line), `DebugExceptionHelperPopup`, `DebugDataTipPopup`, `DebugCallStackPanel`, `DebugVariablesPanel`, `DebugWatchPanel`, `DebugImmediatePanel`, `DebugBreakpointsPanel`, `DebugModulesPanel`, `StackTraceExplorerPanel`, `CallHierarchyPanel`, `AttachProcessWindow` | Theme-aware shadcn UI panels, Visual Studio keybindings, and editor integration. |

---

## Bundling `netcoredbg`

`NetCoreDbgLocator` resolves the debugger binary in the following order:
1. `plugins/NetStar.Plugin.CSharp/netcoredbg/<rid>/netcoredbg[.exe]` (bundled with the IDE)
2. `plugins/NetStar.Plugin.CSharp/netcoredbg/netcoredbg[.exe]`
3. `plugins/NetStar.Plugin.CSharp/netcoredbg[.exe]`
4. `PATH` environment variable (fallback for local development)

`NetStar.Plugin.CSharp.csproj` includes the `CopyBundledNetCoreDbg` MSBuild target that automatically copies any files under `plugins/NetStar.Plugin.CSharp/netcoredbg/` to the plugin output directory on `Build` and `Publish`.

---

## Keybindings (Visual Studio Standard)

| Action | Shortcut |
|---|---|
| Start Debugging / Continue | `F5` |
| Start Without Debugging | `Ctrl+F5` |
| Stop Debugging | `Shift+F5` |
| Restart Debugging | `Ctrl+Shift+F5` |
| Break All / Pause | `Ctrl+Alt+Break` |
| Step Over | `F10` |
| Step Into | `F11` |
| Step Out | `Shift+F11` |
| Run to Cursor | `Ctrl+F10` |
| Toggle Breakpoint | `F9` |
| Delete All Breakpoints | `Ctrl+Shift+F9` |
| Attach to Process | `Ctrl+Alt+P` |
| Call Hierarchy | `Ctrl+K` (or **Debug → Call Hierarchy**) |

---

## Editor Gutter & Theme Tokens

`CodeEditorControl` reserves a left breakpoint column (`18 px`) next to line numbers. Clicking the column toggles a breakpoint on that line. All visuals resolve strictly from semantic theme tokens defined in both `dark` and `light` bases (`BuiltInThemes`):

- `editor.breakpoint` — verified enabled breakpoint
- `editor.breakpointDisabled` — disabled breakpoint
- `editor.breakpointUnverified` — unverified breakpoint during an active session
- `editor.breakpointConditional` — conditional, hit-count, or logpoint breakpoint
- `editor.executionLine` — active paused line background highlight
- `editor.executionArrow` — execution pointer arrow in the gutter
- `debug.inlineValueForeground` — inline debug values
- `debug.exceptionBackground` — exception helper banner background

---

## Persistence (`.ns/debug.json`)

Line breakpoints, function breakpoints, exception filters, and watch expressions are persisted per workspace in `<workspaceRoot>/.ns/debug.json`. `BreakpointStore.AdjustLinesForEdit` shifts or removes breakpoints automatically when lines are inserted or deleted.

---

## Exception Helper Popup & Stack Trace Integration

When execution pauses with `DebugStopReason.Exception`, `DebugService` fetches `DebugExceptionInfo` asynchronously and exposes it through `CurrentException` and `CurrentExceptionChanged`:

- **SDK Contract (`DebugExceptionInfo`)**: Includes optional `VariablesReference` (default `0`) and `EvaluateName` (default `null`) so debug adapters can expose the live exception object for interactive inspection while remaining backward compatible.
- **Inline Popup (`DebugExceptionHelperPopup`)**: Anchored directly under the paused line in `CodeEditorControl`. Shows the exception type, concise message (plus inner exception summary when available), a collapsible **Inspect exception object** tree (`DebugObjectTreeView`, using `VariablesReference` or falling back to evaluating `EvaluateName` / `"$exception"`), and a **Send to Stack Trace Explorer** button.
- **Call Stack Banner**: `DebugCallStackPanel` also displays a **Stack Trace Explorer** button on the exception banner.
- **Stack Trace Explorer Loading**: `StackTraceParser.FormatException(DebugExceptionInfo)` formats the exception header, inner exception, and stack trace text for `StackTraceExplorerPanel.LoadStackTrace(string)`.

---

## Static Analysis Tools (No Debugger Required)

- **Stack Trace Explorer (`debug.stackTrace`)**: Paste any .NET exception stack trace (English or Czech formats, Windows or POSIX paths, inner exceptions, async boundaries) to get clickable `file:line` navigation.
- **Call Hierarchy (`editor.callHierarchy`)**: Uses Roslyn semantic analysis inside `CSharpWorkspaceService` (`AdhocWorkspace`) to display lazy-loaded **Incoming Calls** and **Outgoing Calls** without requiring a running process or persistent disk storage.

---

## Tests

Automated tests in `tests/NetStar.Tests/`:
- `BreakpointStoreTests`
- `WatchStoreTests`
- `StackTraceParserTests`
- `DebugServiceTests`
- `DapTransportTests`
- `NetCoreDbgLocatorTests`
- `CSharpCallHierarchyProviderTests`
