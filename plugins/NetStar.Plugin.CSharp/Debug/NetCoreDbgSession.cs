using System.Diagnostics;
using System.Text.Json;
using NetStar.Plugin.CSharp.Debug.Dap;
using NetStar.Sdk;

namespace NetStar.Plugin.CSharp.Debug;

/// <summary>
/// Active <see cref="IDebugSession"/> backed by <c>netcoredbg --interpreter=vscode</c>.
/// </summary>
public sealed class NetCoreDbgSession : IDebugSession
{
    private readonly Process _process;
    private readonly DapTransport _transport;
    private readonly List<BreakpointSpec> _activeRunToCursor = [];
    private HashSet<string> _enabledExceptionFilters = new(StringComparer.OrdinalIgnoreCase);
    private LaunchProfile? _launchBrowserProfile;
    private string? _fallbackBrowserUrl;
    private int _browserLaunched;
    private int _disposed;

    public event EventHandler<DebugEvent>? EventReceived;

    internal NetCoreDbgSession(Process process, DapTransport transport)
    {
        _process = process;
        _transport = transport;
        _transport.EventReceived += OnDapEvent;
        _transport.Closed += OnTransportClosed;
    }

    internal void ConfigureAutoLaunchBrowser(string? fallbackUrl, LaunchProfile profile)
    {
        _fallbackBrowserUrl = fallbackUrl;
        _launchBrowserProfile = profile;
        Interlocked.Exchange(ref _browserLaunched, 0);
    }

    public async Task ContinueAsync(int? threadId = null, CancellationToken cancellationToken = default)
    {
        var args = threadId.HasValue ? new { threadId = threadId.Value } : new { threadId = 1 };
        await _transport.SendRequestAsync("continue", args, cancellationToken).ConfigureAwait(false);
    }

    public async Task PauseAsync(int? threadId = null, CancellationToken cancellationToken = default)
    {
        var args = threadId.HasValue ? new { threadId = threadId.Value } : new { threadId = 1 };
        await _transport.SendRequestAsync("pause", args, cancellationToken).ConfigureAwait(false);
    }

    public async Task StepOverAsync(int threadId, CancellationToken cancellationToken = default) =>
        await _transport.SendRequestAsync("next", new { threadId }, cancellationToken).ConfigureAwait(false);

    public async Task StepIntoAsync(int threadId, CancellationToken cancellationToken = default) =>
        await _transport.SendRequestAsync("stepIn", new { threadId }, cancellationToken).ConfigureAwait(false);

    public async Task StepOutAsync(int threadId, CancellationToken cancellationToken = default) =>
        await _transport.SendRequestAsync("stepOut", new { threadId }, cancellationToken).ConfigureAwait(false);

    public async Task RunToCursorAsync(string filePath, int line, int? threadId = null, CancellationToken cancellationToken = default)
    {
        var tempBp = new BreakpointSpec
        {
            Id = $"__run_to_cursor_{Guid.NewGuid():N}",
            FilePath = filePath,
            Line = line,
            Enabled = true
        };

        lock (_activeRunToCursor)
        {
            _activeRunToCursor.Add(tempBp);
        }

        await SetBreakpointsAsync(filePath, [tempBp], cancellationToken).ConfigureAwait(false);
        await ContinueAsync(threadId, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<BreakpointStatus>> SetBreakpointsAsync(
        string filePath,
        IReadOnlyList<BreakpointSpec> breakpoints,
        CancellationToken cancellationToken = default)
    {
        var enabled = breakpoints.Where(b => b.Enabled).ToList();
        var normalizedPath = !string.IsNullOrWhiteSpace(filePath)
            ? TryGetFullPath(filePath)
            : filePath;
        var args = new
        {
            source = new DapSource { Path = normalizedPath, Name = Path.GetFileName(normalizedPath) },
            breakpoints = enabled.Select(b => new DapSourceBreakpoint
            {
                Line = b.Line,
                Column = b.Column,
                Condition = string.IsNullOrWhiteSpace(b.Condition) ? null : b.Condition,
                HitCondition = string.IsNullOrWhiteSpace(b.HitCondition) ? null : b.HitCondition,
                LogMessage = string.IsNullOrWhiteSpace(b.LogMessage) ? null : b.LogMessage
            }).ToList()
        };

        var body = await _transport.SendRequestAsync<DapSetBreakpointsResponseBody>(
            "setBreakpoints",
            args,
            cancellationToken).ConfigureAwait(false);

        var statuses = new List<BreakpointStatus>(enabled.Count);
        for (var i = 0; i < enabled.Count; i++)
        {
            var resp = body is not null && i < body.Breakpoints.Count ? body.Breakpoints[i] : null;
            statuses.Add(new BreakpointStatus(
                enabled[i].Id,
                resp?.Verified ?? false,
                resp?.Line ?? enabled[i].Line,
                resp?.Message));
        }

        return statuses;
    }

    public async Task<IReadOnlyList<BreakpointStatus>> SetFunctionBreakpointsAsync(
        IReadOnlyList<FunctionBreakpointSpec> breakpoints,
        CancellationToken cancellationToken = default)
    {
        var enabled = breakpoints.Where(b => b.Enabled).ToList();
        var args = new
        {
            breakpoints = enabled.Select(b => new DapFunctionBreakpoint
            {
                Name = b.Name,
                Condition = string.IsNullOrWhiteSpace(b.Condition) ? null : b.Condition
            }).ToList()
        };

        var body = await _transport.SendRequestAsync<DapSetBreakpointsResponseBody>(
            "setFunctionBreakpoints",
            args,
            cancellationToken).ConfigureAwait(false);

        var statuses = new List<BreakpointStatus>(enabled.Count);
        for (var i = 0; i < enabled.Count; i++)
        {
            var resp = body is not null && i < body.Breakpoints.Count ? body.Breakpoints[i] : null;
            statuses.Add(new BreakpointStatus(
                enabled[i].Id,
                resp?.Verified ?? false,
                resp?.Line,
                resp?.Message));
        }

        return statuses;
    }

    public async Task SetExceptionFiltersAsync(
        IReadOnlyCollection<string> enabledFilterIds,
        CancellationToken cancellationToken = default)
    {
        var filters = enabledFilterIds.ToList();
        lock (_enabledExceptionFilters)
        {
            _enabledExceptionFilters = new HashSet<string>(filters, StringComparer.OrdinalIgnoreCase);
        }

        await _transport.SendRequestAsync(
            "setExceptionBreakpoints",
            new { filters },
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<DebugThreadInfo>> GetThreadsAsync(CancellationToken cancellationToken = default)
    {
        var body = await _transport.SendRequestAsync<DapThreadsResponseBody>("threads", cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        return body?.Threads.Select(t => new DebugThreadInfo(t.Id, t.Name)).ToList() ?? [];
    }

    public async Task<IReadOnlyList<DebugStackFrame>> GetStackTraceAsync(
        int threadId,
        int startFrame = 0,
        int maxFrames = 100,
        CancellationToken cancellationToken = default)
    {
        var body = await _transport.SendRequestAsync<DapStackTraceResponseBody>(
            "stackTrace",
            new { threadId, startFrame, levels = maxFrames },
            cancellationToken).ConfigureAwait(false);

        if (body is null)
        {
            return [];
        }

        return body.StackFrames.Select(f => new DebugStackFrame(
            Id: f.Id,
            Name: f.Name,
            FilePath: f.Source?.Path,
            Line: f.Line > 0 ? f.Line : null,
            Column: f.Column > 0 ? f.Column : null,
            ModuleName: f.ModuleId,
            IsExternalCode: string.Equals(f.PresentationHint, "subtle", StringComparison.OrdinalIgnoreCase) ||
                            string.IsNullOrWhiteSpace(f.Source?.Path))).ToList();
    }

    public async Task<IReadOnlyList<DebugScope>> GetScopesAsync(int frameId, CancellationToken cancellationToken = default)
    {
        var body = await _transport.SendRequestAsync<DapScopesResponseBody>(
            "scopes",
            new { frameId },
            cancellationToken).ConfigureAwait(false);

        return body?.Scopes.Select(s => new DebugScope(s.Name, s.VariablesReference, s.Expensive)).ToList() ?? [];
    }

    public async Task<IReadOnlyList<DebugVariable>> GetVariablesAsync(
        int variablesReference,
        CancellationToken cancellationToken = default)
    {
        var body = await _transport.SendRequestAsync<DapVariablesResponseBody>(
            "variables",
            new { variablesReference },
            cancellationToken).ConfigureAwait(false);

        return body?.Variables.Select(v => new DebugVariable(
            Name: v.Name,
            Value: v.Value,
            Type: v.Type,
            EvaluateName: v.EvaluateName,
            VariablesReference: v.VariablesReference,
            HasChildren: v.VariablesReference > 0)).ToList() ?? [];
    }

    public async Task<DebugVariable?> SetVariableAsync(
        int variablesReference,
        string name,
        string value,
        CancellationToken cancellationToken = default)
    {
        var body = await _transport.SendRequestAsync<DapSetVariableResponseBody>(
            "setVariable",
            new { variablesReference, name, value },
            cancellationToken).ConfigureAwait(false);

        if (body is null)
        {
            return null;
        }

        return new DebugVariable(
            Name: name,
            Value: body.Value,
            Type: body.Type,
            VariablesReference: body.VariablesReference,
            HasChildren: body.VariablesReference > 0);
    }

    public async Task<DebugEvaluateResult> EvaluateAsync(
        string expression,
        int? frameId,
        DebugEvaluateContext context,
        CancellationToken cancellationToken = default)
    {
        var dapContext = context switch
        {
            DebugEvaluateContext.Repl => "repl",
            DebugEvaluateContext.Hover => "hover",
            _ => "watch"
        };

        try
        {
            var body = await _transport.SendRequestAsync<DapEvaluateResponseBody>(
                "evaluate",
                new { expression, frameId, context = dapContext },
                cancellationToken).ConfigureAwait(false);

            return body is null
                ? new DebugEvaluateResult(string.Empty)
                : new DebugEvaluateResult(body.Result, body.Type, body.VariablesReference);
        }
        catch (DapProtocolException ex)
        {
            return new DebugEvaluateResult(ex.Message, IsError: true);
        }
    }

    public async Task<IReadOnlyList<DebugModuleInfo>> GetModulesAsync(CancellationToken cancellationToken = default)
    {
        var body = await _transport.SendRequestAsync<DapModulesResponseBody>(
            "modules",
            new { startModule = 0, moduleCount = 200 },
            cancellationToken).ConfigureAwait(false);

        return body?.Modules.Select(m => new DebugModuleInfo(
            Name: m.Name,
            Path: m.Path,
            SymbolStatus: m.SymbolStatus,
            Version: m.Version,
            IsOptimized: m.IsOptimized ?? false)).ToList() ?? [];
    }

    public async Task<DebugExceptionInfo?> GetExceptionInfoAsync(int threadId, CancellationToken cancellationToken = default)
    {
        var body = await _transport.SendRequestAsync<DapExceptionInfoResponseBody>(
            "exceptionInfo",
            new { threadId },
            cancellationToken).ConfigureAwait(false);

        if (body is null)
        {
            return null;
        }

        var inner = body.Details?.InnerException?.FirstOrDefault();
        return new DebugExceptionInfo(
            ExceptionType: body.Details?.TypeName ?? body.ExceptionId ?? "Exception",
            Message: body.Details?.Message ?? body.Description,
            StackTrace: body.Details?.StackTrace,
            InnerExceptionType: inner?.TypeName,
            InnerExceptionMessage: inner?.Message);
    }

    public async Task TerminateAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            await _transport.SendRequestAsync("disconnect", new { terminateDebuggee = true }, cancellationToken)
                .ConfigureAwait(false);
        }
        catch
        {
            // Process may already have exited.
        }
    }

    private void OnDapEvent(object? sender, DapEvent e)
    {
        if (e.Body is not JsonElement body)
        {
            if (string.Equals(e.EventName, "terminated", StringComparison.OrdinalIgnoreCase))
            {
                EventReceived?.Invoke(this, new DebugEvent { Kind = DebugEventKind.Terminated });
            }

            return;
        }

        switch (e.EventName)
        {
            case "stopped":
                var reasonStr = body.TryGetProperty("reason", out var rp) ? rp.GetString() : null;
                var stopReason = MapStopReason(reasonStr);
                var threadId = body.TryGetProperty("threadId", out var tp) ? tp.GetInt32() : (int?)null;
                var text = body.TryGetProperty("text", out var txt) ? txt.GetString() : null;

                if (stopReason == DebugStopReason.Exception)
                {
                    bool suppressExceptionStop;
                    lock (_enabledExceptionFilters)
                    {
                        suppressExceptionStop = _enabledExceptionFilters.Count == 0;
                    }

                    if (suppressExceptionStop)
                    {
                        _ = ContinueAsync(threadId);
                        break;
                    }
                }

                EventReceived?.Invoke(this, new DebugEvent
                {
                    Kind = DebugEventKind.Stopped,
                    StopReason = stopReason,
                    ThreadId = threadId,
                    Message = text
                });
                break;

            case "continued":
                EventReceived?.Invoke(this, new DebugEvent
                {
                    Kind = DebugEventKind.Continued,
                    ThreadId = body.TryGetProperty("threadId", out var ctp) ? ctp.GetInt32() : null
                });
                break;

            case "output":
                var category = body.TryGetProperty("category", out var cat) ? cat.GetString() : "console";
                var output = body.TryGetProperty("output", out var op) ? op.GetString() : null;
                if (!string.IsNullOrEmpty(output))
                {
                    var trimmed = output.TrimEnd('\r', '\n');
                    TryLaunchBrowserFromOutput(trimmed);
                    EventReceived?.Invoke(this, new DebugEvent
                    {
                        Kind = DebugEventKind.Output,
                        Message = trimmed,
                        IsError = string.Equals(category, "stderr", StringComparison.OrdinalIgnoreCase)
                    });
                }
                break;

            case "exited":
                EventReceived?.Invoke(this, new DebugEvent
                {
                    Kind = DebugEventKind.Exited,
                    ExitCode = body.TryGetProperty("exitCode", out var ec) ? ec.GetInt32() : null
                });
                break;

            case "terminated":
                EventReceived?.Invoke(this, new DebugEvent { Kind = DebugEventKind.Terminated });
                break;

            case "module":
                if (body.TryGetProperty("module", out var modElem))
                {
                    var mod = modElem.Deserialize<DapModule>(DapJson.Options);
                    if (mod is not null)
                    {
                        EventReceived?.Invoke(this, new DebugEvent
                        {
                            Kind = DebugEventKind.Module,
                            Module = new DebugModuleInfo(mod.Name, mod.Path, mod.SymbolStatus, mod.Version, mod.IsOptimized ?? false)
                        });
                    }
                }
                break;
        }
    }

    private void OnTransportClosed(object? sender, Exception? ex) =>
        EventReceived?.Invoke(this, new DebugEvent { Kind = DebugEventKind.Terminated, Message = ex?.Message });

    private void TryLaunchBrowserFromOutput(string outputLine)
    {
        if (_launchBrowserProfile is null || Volatile.Read(ref _browserLaunched) != 0)
        {
            return;
        }

        var listeningUrl = BlazorDebugHelper.ExtractListeningUrl(outputLine);
        if (listeningUrl is null)
        {
            return;
        }

        if (Interlocked.Exchange(ref _browserLaunched, 1) != 0)
        {
            return;
        }

        var url = BlazorDebugHelper.ResolveBrowserUrl(_launchBrowserProfile, listeningUrl) ?? _fallbackBrowserUrl;
        if (string.IsNullOrWhiteSpace(url))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch
        {
            // Browser launch failure must not tear down the debug session.
        }
    }

    private static string TryGetFullPath(string path)
    {
        try
        {
            return Path.GetFullPath(path);
        }
        catch
        {
            return path;
        }
    }

    private static DebugStopReason MapStopReason(string? reason) => reason?.ToLowerInvariant() switch
    {
        "breakpoint" => DebugStopReason.Breakpoint,
        "function breakpoint" => DebugStopReason.FunctionBreakpoint,
        "step" => DebugStopReason.Step,
        "pause" => DebugStopReason.Pause,
        "exception" => DebugStopReason.Exception,
        "entry" => DebugStopReason.Entry,
        _ => DebugStopReason.Unknown
    };

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _transport.EventReceived -= OnDapEvent;
        _transport.Closed -= OnTransportClosed;
        await _transport.DisposeAsync().ConfigureAwait(false);

        try
        {
            if (!_process.HasExited)
            {
                _process.Kill(entireProcessTree: true);
            }
        }
        catch
        {
        }
        finally
        {
            _process.Dispose();
        }
    }
}
