using NetStar.Core.Launch;
using NetStar.Sdk;

namespace NetStar.Core.Debug;

/// <summary>
/// Core orchestrator managing registered <see cref="IDebugAdapterProvider"/>s, the active
/// <see cref="IDebugSession"/>, breakpoint/watch stores, and debug lifecycle transitions.
/// </summary>
public sealed class DebugService : IAsyncDisposable
{
    private readonly Dictionary<string, IDebugAdapterProvider> _providers = new(StringComparer.OrdinalIgnoreCase);
    private readonly LaunchService? _launchService;
    private readonly object _sync = new();

    private string? _workspaceRoot;
    private IDebugAdapterProvider? _activeProvider;
    private IDebugSession? _activeSession;
    private DebugSessionState _state = DebugSessionState.Idle;
    private int? _activeThreadId;
    private int? _activeFrameId;
    private DebugStackFrame? _activeFrame;
    private DebugExceptionInfo? _currentException;
    private CancellationTokenSource? _exceptionFetchCts;
    private CancellationTokenSource? _activeCts;
    private LaunchProfile? _lastLaunchProfile;

    public BreakpointStore Breakpoints { get; }
    public WatchStore Watches { get; }

    public DebugService(
        LaunchService? launchService = null,
        BreakpointStore? breakpoints = null,
        WatchStore? watches = null)
    {
        _launchService = launchService;
        Breakpoints = breakpoints ?? new BreakpointStore();
        Watches = watches ?? new WatchStore();

        Breakpoints.FileBreakpointsChanged += OnFileBreakpointsChanged;
        Breakpoints.FunctionBreakpointsChanged += OnFunctionBreakpointsChanged;
        Breakpoints.ExceptionFiltersChanged += OnExceptionFiltersChanged;
    }

    public IReadOnlyCollection<IDebugAdapterProvider> Providers
    {
        get
        {
            lock (_sync)
            {
                return _providers.Values.ToList();
            }
        }
    }

    public DebugSessionState State
    {
        get
        {
            lock (_sync)
            {
                return _state;
            }
        }
    }

    public int? ActiveThreadId
    {
        get
        {
            lock (_sync)
            {
                return _activeThreadId;
            }
        }
    }

    public int? ActiveFrameId
    {
        get
        {
            lock (_sync)
            {
                return _activeFrameId;
            }
        }
    }

    public DebugStackFrame? ActiveFrame
    {
        get
        {
            lock (_sync)
            {
                return _activeFrame;
            }
        }
    }

    public bool IsAvailable
    {
        get
        {
            lock (_sync)
            {
                return _activeProvider is not null && !string.IsNullOrWhiteSpace(_workspaceRoot);
            }
        }
    }

    public bool CanStart => IsAvailable && State == DebugSessionState.Idle;
    public bool CanPause => State == DebugSessionState.Running;
    public bool CanContinue => State == DebugSessionState.Paused;
    public bool CanStep => State == DebugSessionState.Paused && ActiveThreadId.HasValue;
    public bool CanStop => State is DebugSessionState.Starting or DebugSessionState.Running or DebugSessionState.Paused;

    public event EventHandler<DebugSessionState>? StateChanged;
    public event EventHandler<DebugEvent>? EventReceived;
    public event EventHandler<DebugStackFrame?>? ActiveFrameChanged;
    public event EventHandler<DebugExceptionInfo?>? CurrentExceptionChanged;
    public event EventHandler<LaunchOutputLine>? OutputReceived;

    public void Register(IDebugAdapterProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        lock (_sync)
        {
            _providers[provider.Id] = provider;
        }
    }

    public bool Unregister(string providerId)
    {
        lock (_sync)
        {
            return _providers.Remove(providerId);
        }
    }

    public IDebugAdapterProvider? ResolveProvider(string workspaceRoot)
    {
        if (string.IsNullOrWhiteSpace(workspaceRoot))
        {
            return null;
        }

        lock (_sync)
        {
            return _providers.Values
                .Where(p => p.CanHandle(workspaceRoot))
                .OrderByDescending(p => p.Priority)
                .ThenBy(p => p.Id, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault();
        }
    }

    public void SetWorkspaceRoot(string? workspaceRoot)
    {
        IDebugAdapterProvider? provider = string.IsNullOrWhiteSpace(workspaceRoot)
            ? null
            : ResolveProvider(workspaceRoot);

        lock (_sync)
        {
            _workspaceRoot = workspaceRoot;
            _activeProvider = provider;
        }

        Breakpoints.LoadForWorkspace(workspaceRoot);
        Watches.LoadForWorkspace(workspaceRoot);
    }

    public async Task<bool> StartDebuggingAsync(
        LaunchProfile? profile = null,
        bool buildFirst = true,
        CancellationToken cancellationToken = default)
    {
        IDebugAdapterProvider? provider;
        string? root;
        LaunchProfile? targetProfile;
        CancellationTokenSource cts;

        lock (_sync)
        {
            if (_state != DebugSessionState.Idle || _activeProvider is null || string.IsNullOrWhiteSpace(_workspaceRoot))
            {
                return false;
            }

            provider = _activeProvider;
            root = _workspaceRoot;
            targetProfile = profile ?? _launchService?.SelectedProfile;
            if (targetProfile is null)
            {
                return false;
            }

            _lastLaunchProfile = targetProfile;
            cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            _activeCts = cts;
        }

        SetState(DebugSessionState.Starting);
        try
        {
            if (buildFirst && _launchService is not null)
            {
                var built = await _launchService.BuildAsync(cts.Token).ConfigureAwait(false);
                if (!built || cts.IsCancellationRequested)
                {
                    EmitOutput("Build failed. Debugging cancelled.", isError: true);
                    await CleanupSessionAsync().ConfigureAwait(false);
                    return false;
                }
            }

            var initialState = Breakpoints.CreateInitialState();
            var session = await provider.StartLaunchAsync(root, targetProfile, initialState, cts.Token)
                .ConfigureAwait(false);

            AttachSession(session);
            SetState(DebugSessionState.Running);
            return true;
        }
        catch (OperationCanceledException)
        {
            await CleanupSessionAsync().ConfigureAwait(false);
            return false;
        }
        catch (Exception ex)
        {
            EmitOutput($"Failed to start debugger: {ex.Message}", isError: true);
            await CleanupSessionAsync().ConfigureAwait(false);
            return false;
        }
    }

    public async Task<bool> AttachAsync(int processId, CancellationToken cancellationToken = default)
    {
        IDebugAdapterProvider? provider;
        CancellationTokenSource cts;

        lock (_sync)
        {
            if (_state != DebugSessionState.Idle || _activeProvider is null)
            {
                return false;
            }

            provider = _activeProvider;
            cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            _activeCts = cts;
        }

        SetState(DebugSessionState.Starting);
        try
        {
            var initialState = Breakpoints.CreateInitialState();
            var session = await provider.StartAttachAsync(processId, initialState, cts.Token)
                .ConfigureAwait(false);

            AttachSession(session);
            SetState(DebugSessionState.Running);
            return true;
        }
        catch (Exception ex)
        {
            EmitOutput($"Failed to attach debugger: {ex.Message}", isError: true);
            await CleanupSessionAsync().ConfigureAwait(false);
            return false;
        }
    }

    public async Task<IReadOnlyList<DebugProcessInfo>> ListProcessesAsync(CancellationToken cancellationToken = default)
    {
        IDebugAdapterProvider? provider;
        lock (_sync)
        {
            provider = _activeProvider;
        }

        if (provider is null)
        {
            return [];
        }

        return await provider.ListProcessesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task ContinueAsync(CancellationToken cancellationToken = default)
    {
        var session = GetSession();
        if (session is null || State != DebugSessionState.Paused)
        {
            return;
        }

        await session.ContinueAsync(ActiveThreadId, cancellationToken).ConfigureAwait(false);
        SetActiveFrame(null, null);
        SetState(DebugSessionState.Running);
    }

    public async Task PauseAsync(CancellationToken cancellationToken = default)
    {
        var session = GetSession();
        if (session is null || State != DebugSessionState.Running)
        {
            return;
        }

        await session.PauseAsync(ActiveThreadId, cancellationToken).ConfigureAwait(false);
    }

    public async Task StepOverAsync(CancellationToken cancellationToken = default)
    {
        var session = GetSession();
        var threadId = ActiveThreadId;
        if (session is null || threadId is null || State != DebugSessionState.Paused)
        {
            return;
        }

        await session.StepOverAsync(threadId.Value, cancellationToken).ConfigureAwait(false);
        SetActiveFrame(null, null);
        SetState(DebugSessionState.Running);
    }

    public async Task StepIntoAsync(CancellationToken cancellationToken = default)
    {
        var session = GetSession();
        var threadId = ActiveThreadId;
        if (session is null || threadId is null || State != DebugSessionState.Paused)
        {
            return;
        }

        await session.StepIntoAsync(threadId.Value, cancellationToken).ConfigureAwait(false);
        SetActiveFrame(null, null);
        SetState(DebugSessionState.Running);
    }

    public async Task StepOutAsync(CancellationToken cancellationToken = default)
    {
        var session = GetSession();
        var threadId = ActiveThreadId;
        if (session is null || threadId is null || State != DebugSessionState.Paused)
        {
            return;
        }

        await session.StepOutAsync(threadId.Value, cancellationToken).ConfigureAwait(false);
        SetActiveFrame(null, null);
        SetState(DebugSessionState.Running);
    }

    public async Task RunToCursorAsync(string filePath, int line, CancellationToken cancellationToken = default)
    {
        var session = GetSession();
        if (session is null || State != DebugSessionState.Paused)
        {
            return;
        }

        await session.RunToCursorAsync(filePath, line, ActiveThreadId, cancellationToken).ConfigureAwait(false);
        SetActiveFrame(null, null);
        SetState(DebugSessionState.Running);
    }

    public async Task RestartAsync(CancellationToken cancellationToken = default)
    {
        LaunchProfile? profile;
        lock (_sync)
        {
            profile = _lastLaunchProfile ?? _launchService?.SelectedProfile;
        }

        await StopAsync(cancellationToken).ConfigureAwait(false);
        if (profile is not null)
        {
            await StartDebuggingAsync(profile, buildFirst: true, cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        IDebugSession? session;
        CancellationTokenSource? cts;

        lock (_sync)
        {
            session = _activeSession;
            cts = _activeCts;
            if (_state == DebugSessionState.Idle && session is null)
            {
                return;
            }
        }

        SetState(DebugSessionState.Stopping);

        if (cts is not null)
        {
            try
            {
                await cts.CancelAsync().ConfigureAwait(false);
            }
            catch (ObjectDisposedException)
            {
            }
        }

        if (session is not null)
        {
            try
            {
                await session.TerminateAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                EmitOutput($"Error stopping debugger: {ex.Message}", isError: true);
            }
        }

        await CleanupSessionAsync().ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<DebugThreadInfo>> GetThreadsAsync(CancellationToken cancellationToken = default)
    {
        var session = GetSession();
        return session is null ? [] : await session.GetThreadsAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<DebugStackFrame>> GetStackTraceAsync(
        int threadId,
        CancellationToken cancellationToken = default)
    {
        var session = GetSession();
        return session is null ? [] : await session.GetStackTraceAsync(threadId, cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<DebugScope>> GetScopesAsync(int frameId, CancellationToken cancellationToken = default)
    {
        var session = GetSession();
        return session is null ? [] : await session.GetScopesAsync(frameId, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<DebugVariable>> GetVariablesAsync(
        int variablesReference,
        CancellationToken cancellationToken = default)
    {
        var session = GetSession();
        return session is null ? [] : await session.GetVariablesAsync(variablesReference, cancellationToken).ConfigureAwait(false);
    }

    public async Task<DebugVariable?> SetVariableAsync(
        int variablesReference,
        string name,
        string value,
        CancellationToken cancellationToken = default)
    {
        var session = GetSession();
        return session is null ? null : await session.SetVariableAsync(variablesReference, name, value, cancellationToken).ConfigureAwait(false);
    }

    public async Task<DebugEvaluateResult> EvaluateAsync(
        string expression,
        DebugEvaluateContext context = DebugEvaluateContext.Watch,
        CancellationToken cancellationToken = default)
    {
        var session = GetSession();
        if (session is null)
        {
            return new DebugEvaluateResult("No active debug session.", IsError: true);
        }

        return await session.EvaluateAsync(expression, ActiveFrameId, context, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<DebugModuleInfo>> GetModulesAsync(CancellationToken cancellationToken = default)
    {
        var session = GetSession();
        return session is null ? [] : await session.GetModulesAsync(cancellationToken).ConfigureAwait(false);
    }

    public DebugExceptionInfo? CurrentException
    {
        get
        {
            lock (_sync)
            {
                return _currentException;
            }
        }
    }

    public async Task<DebugExceptionInfo?> GetExceptionInfoAsync(CancellationToken cancellationToken = default)
    {
        var session = GetSession();
        var threadId = ActiveThreadId;
        if (session is null || threadId is null)
        {
            return null;
        }

        return await session.GetExceptionInfoAsync(threadId.Value, cancellationToken).ConfigureAwait(false);
    }

    public void SelectActiveFrame(int threadId, DebugStackFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        lock (_sync)
        {
            _activeThreadId = threadId;
        }

        SetActiveFrame(frame.Id, frame);
    }

    private void AttachSession(IDebugSession session)
    {
        lock (_sync)
        {
            _activeSession = session;
        }

        session.EventReceived += OnSessionEventReceived;
    }

    private void OnSessionEventReceived(object? sender, DebugEvent e)
    {
        switch (e.Kind)
        {
            case DebugEventKind.Stopped:
                lock (_sync)
                {
                    _activeThreadId = e.ThreadId;
                }

                SetState(DebugSessionState.Paused);
                if (e.StopReason == DebugStopReason.Exception && e.ThreadId is int exceptionThreadId)
                {
                    _ = FetchCurrentExceptionAsync(exceptionThreadId);
                }
                else
                {
                    SetCurrentException(null);
                }

                break;

            case DebugEventKind.Continued:
                SetCurrentException(null);
                SetActiveFrame(null, null);
                SetState(DebugSessionState.Running);
                break;

            case DebugEventKind.Output when !string.IsNullOrEmpty(e.Message):
                EmitOutput(e.Message, e.IsError);
                break;

            case DebugEventKind.BreakpointChanged when e.BreakpointStatus is not null:
                Breakpoints.UpdateStatuses([e.BreakpointStatus]);
                break;

            case DebugEventKind.Terminated:
                _ = CleanupSessionAsync();
                break;
        }

        EventReceived?.Invoke(this, e);
    }

    private async void OnFileBreakpointsChanged(object? sender, string filePath)
    {
        var session = GetSession();
        if (session is null)
        {
            return;
        }

        try
        {
            var bps = Breakpoints.GetForFile(filePath);
            var statuses = await session.SetBreakpointsAsync(filePath, bps).ConfigureAwait(false);
            Breakpoints.UpdateStatuses(statuses);
        }
        catch (Exception ex)
        {
            EmitOutput($"Failed to sync breakpoints: {ex.Message}", isError: true);
        }
    }

    private async void OnFunctionBreakpointsChanged(object? sender, EventArgs e)
    {
        var session = GetSession();
        if (session is null)
        {
            return;
        }

        try
        {
            var statuses = await session.SetFunctionBreakpointsAsync(Breakpoints.AllFunctionBreakpoints)
                .ConfigureAwait(false);
            Breakpoints.UpdateStatuses(statuses);
        }
        catch (Exception ex)
        {
            EmitOutput($"Failed to sync function breakpoints: {ex.Message}", isError: true);
        }
    }

    private async void OnExceptionFiltersChanged(object? sender, EventArgs e)
    {
        var session = GetSession();
        if (session is null)
        {
            return;
        }

        try
        {
            await session.SetExceptionFiltersAsync(Breakpoints.EnabledExceptionFilters).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            EmitOutput($"Failed to sync exception filters: {ex.Message}", isError: true);
        }
    }

    private async Task CleanupSessionAsync()
    {
        IDebugSession? session;
        CancellationTokenSource? cts;

        lock (_sync)
        {
            session = _activeSession;
            cts = _activeCts;
            _activeSession = null;
            _activeCts = null;
            _activeThreadId = null;
        }

        if (session is not null)
        {
            session.EventReceived -= OnSessionEventReceived;
            try
            {
                await session.DisposeAsync().ConfigureAwait(false);
            }
            catch
            {
            }
        }

        cts?.Dispose();
        Breakpoints.ClearStatuses();
        SetCurrentException(null);
        SetActiveFrame(null, null);
        SetState(DebugSessionState.Idle);
    }

    private async Task FetchCurrentExceptionAsync(int threadId)
    {
        CancellationTokenSource cts;
        IDebugSession? session;
        lock (_sync)
        {
            _exceptionFetchCts?.Cancel();
            _exceptionFetchCts?.Dispose();
            cts = new CancellationTokenSource();
            _exceptionFetchCts = cts;
            session = _activeSession;
        }

        if (session is null)
        {
            return;
        }

        try
        {
            var info = await session.GetExceptionInfoAsync(threadId, cts.Token).ConfigureAwait(false);
            if (cts.IsCancellationRequested || State != DebugSessionState.Paused || ActiveThreadId != threadId)
            {
                return;
            }

            SetCurrentException(info);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            EmitOutput($"Failed to query exception info: {ex.Message}", isError: true);
        }
    }

    private void SetCurrentException(DebugExceptionInfo? info)
    {
        bool changed;
        lock (_sync)
        {
            if (info is null)
            {
                _exceptionFetchCts?.Cancel();
                _exceptionFetchCts?.Dispose();
                _exceptionFetchCts = null;
            }

            changed = !Equals(_currentException, info);
            _currentException = info;
        }

        if (changed)
        {
            CurrentExceptionChanged?.Invoke(this, info);
        }
    }

    private IDebugSession? GetSession()
    {
        lock (_sync)
        {
            return _activeSession;
        }
    }

    private void SetActiveFrame(int? frameId, DebugStackFrame? frame)
    {
        bool changed;
        lock (_sync)
        {
            changed = _activeFrameId != frameId || !Equals(_activeFrame, frame);
            _activeFrameId = frameId;
            _activeFrame = frame;
        }

        if (changed)
        {
            ActiveFrameChanged?.Invoke(this, frame);
        }
    }

    private void SetState(DebugSessionState newState)
    {
        bool changed;
        lock (_sync)
        {
            changed = _state != newState;
            _state = newState;
        }

        if (newState != DebugSessionState.Paused)
        {
            SetCurrentException(null);
        }

        if (changed)
        {
            StateChanged?.Invoke(this, newState);
        }
    }

    private void EmitOutput(string message, bool isError) =>
        OutputReceived?.Invoke(this, new LaunchOutputLine(message, isError));

    public async ValueTask DisposeAsync()
    {
        Breakpoints.FileBreakpointsChanged -= OnFileBreakpointsChanged;
        Breakpoints.FunctionBreakpointsChanged -= OnFunctionBreakpointsChanged;
        Breakpoints.ExceptionFiltersChanged -= OnExceptionFiltersChanged;
        await CleanupSessionAsync().ConfigureAwait(false);
    }
}
