namespace NetStar.Sdk;

/// <summary>
/// Current lifecycle state of a debug session.
/// </summary>
public enum DebugSessionState
{
    Idle,
    Starting,
    Running,
    Paused,
    Stopping
}

/// <summary>
/// Context in which a debug expression is evaluated.
/// </summary>
public enum DebugEvaluateContext
{
    Watch,
    Repl,
    Hover
}

/// <summary>
/// Kind of event emitted by a debug session.
/// </summary>
public enum DebugEventKind
{
    Stopped,
    Continued,
    Output,
    Thread,
    BreakpointChanged,
    Module,
    Exited,
    Terminated
}

/// <summary>
/// Reason why execution paused in a debug session.
/// </summary>
public enum DebugStopReason
{
    Unknown,
    Breakpoint,
    FunctionBreakpoint,
    Step,
    Pause,
    Exception,
    Entry
}

/// <summary>
/// Specification of a source-line breakpoint (including conditional, hit-count, and logpoint variants).
/// </summary>
public sealed record BreakpointSpec
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public required string FilePath { get; init; }
    public required int Line { get; init; }
    public int? Column { get; init; }
    public string? Condition { get; init; }
    public string? HitCondition { get; init; }
    public string? LogMessage { get; init; }
    public bool Enabled { get; init; } = true;

    public bool IsConditional =>
        !string.IsNullOrWhiteSpace(Condition) ||
        !string.IsNullOrWhiteSpace(HitCondition);

    public bool IsLogpoint => !string.IsNullOrWhiteSpace(LogMessage);
}

/// <summary>
/// Specification of a function breakpoint triggered by method/function name.
/// </summary>
public sealed record FunctionBreakpointSpec
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public required string Name { get; init; }
    public string? Condition { get; init; }
    public bool Enabled { get; init; } = true;
}

/// <summary>
/// Runtime verification state reported by the debug adapter for a breakpoint.
/// </summary>
public sealed record BreakpointStatus(
    string Id,
    bool Verified,
    int? ActualLine = null,
    string? Message = null);

/// <summary>
/// Exception breakpoint filter exposed by a debug adapter (e.g. "all", "user-unhandled").
/// </summary>
public sealed record ExceptionFilterOption(
    string Id,
    string Label,
    bool DefaultEnabled = false,
    string? Description = null);

/// <summary>
/// Runtime thread information.
/// </summary>
public sealed record DebugThreadInfo(int Id, string Name);

/// <summary>
/// A single stack frame in a paused thread's call stack.
/// </summary>
public sealed record DebugStackFrame(
    int Id,
    string Name,
    string? FilePath = null,
    int? Line = null,
    int? Column = null,
    string? ModuleName = null,
    bool IsExternalCode = false);

/// <summary>
/// Variable scope inside a stack frame (e.g. Locals, Arguments, Statics).
/// </summary>
public sealed record DebugScope(
    string Name,
    int VariablesReference,
    bool Expensive = false);

/// <summary>
/// A variable or expression value returned by the debug adapter.
/// </summary>
public sealed record DebugVariable(
    string Name,
    string Value,
    string? Type = null,
    string? EvaluateName = null,
    int VariablesReference = 0,
    bool HasChildren = false);

/// <summary>
/// Result of evaluating an expression in Watch, Immediate (REPL), or Hover context.
/// </summary>
public sealed record DebugEvaluateResult(
    string Result,
    string? Type = null,
    int VariablesReference = 0,
    bool IsError = false);

/// <summary>
/// Loaded runtime module and symbol information.
/// </summary>
public sealed record DebugModuleInfo(
    string Name,
    string? Path = null,
    string? SymbolStatus = null,
    string? Version = null,
    bool IsOptimized = false);

/// <summary>
/// Detailed exception information when paused due to an exception.
/// </summary>
public sealed record DebugExceptionInfo(
    string ExceptionType,
    string? Message = null,
    string? StackTrace = null,
    string? InnerExceptionType = null,
    string? InnerExceptionMessage = null,
    int VariablesReference = 0,
    string? EvaluateName = null);

/// <summary>
/// Process entry returned when listing attachable processes.
/// </summary>
public sealed record DebugProcessInfo(
    int ProcessId,
    string Name,
    string? CommandLine = null);

/// <summary>
/// Initial breakpoint and filter state passed when starting a debug session.
/// </summary>
public sealed record DebugInitialState(
    IReadOnlyList<BreakpointSpec> Breakpoints,
    IReadOnlyList<FunctionBreakpointSpec> FunctionBreakpoints,
    IReadOnlyCollection<string> EnabledExceptionFilters);

/// <summary>
/// Event emitted by an active <see cref="IDebugSession"/>.
/// </summary>
public sealed record DebugEvent
{
    public required DebugEventKind Kind { get; init; }
    public DebugStopReason StopReason { get; init; } = DebugStopReason.Unknown;
    public int? ThreadId { get; init; }
    public string? Message { get; init; }
    public bool IsError { get; init; }
    public int? ExitCode { get; init; }
    public BreakpointStatus? BreakpointStatus { get; init; }
    public DebugModuleInfo? Module { get; init; }
}

/// <summary>
/// Represents a single active debugging session against a target process.
/// </summary>
public interface IDebugSession : IAsyncDisposable
{
    event EventHandler<DebugEvent>? EventReceived;

    Task ContinueAsync(int? threadId = null, CancellationToken cancellationToken = default);
    Task PauseAsync(int? threadId = null, CancellationToken cancellationToken = default);
    Task StepOverAsync(int threadId, CancellationToken cancellationToken = default);
    Task StepIntoAsync(int threadId, CancellationToken cancellationToken = default);
    Task StepOutAsync(int threadId, CancellationToken cancellationToken = default);
    Task RunToCursorAsync(string filePath, int line, int? threadId = null, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<BreakpointStatus>> SetBreakpointsAsync(
        string filePath,
        IReadOnlyList<BreakpointSpec> breakpoints,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<BreakpointStatus>> SetFunctionBreakpointsAsync(
        IReadOnlyList<FunctionBreakpointSpec> breakpoints,
        CancellationToken cancellationToken = default);

    Task SetExceptionFiltersAsync(
        IReadOnlyCollection<string> enabledFilterIds,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<DebugThreadInfo>> GetThreadsAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyList<DebugStackFrame>> GetStackTraceAsync(
        int threadId,
        int startFrame = 0,
        int maxFrames = 100,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<DebugScope>> GetScopesAsync(int frameId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<DebugVariable>> GetVariablesAsync(
        int variablesReference,
        CancellationToken cancellationToken = default);

    Task<DebugVariable?> SetVariableAsync(
        int variablesReference,
        string name,
        string value,
        CancellationToken cancellationToken = default);

    Task<DebugEvaluateResult> EvaluateAsync(
        string expression,
        int? frameId,
        DebugEvaluateContext context,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<DebugModuleInfo>> GetModulesAsync(CancellationToken cancellationToken = default);

    Task<DebugExceptionInfo?> GetExceptionInfoAsync(int threadId, CancellationToken cancellationToken = default);

    Task TerminateAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Language-agnostic contract implemented by plugins that provide debugging support (e.g. via DAP).
/// </summary>
public interface IDebugAdapterProvider
{
    string Id { get; }
    int Priority => 0;

    IReadOnlyList<ExceptionFilterOption> ExceptionFilters => [];

    bool CanHandle(string workspaceRoot);

    Task<IDebugSession> StartLaunchAsync(
        string workspaceRoot,
        LaunchProfile profile,
        DebugInitialState initialState,
        CancellationToken cancellationToken = default);

    Task<IDebugSession> StartAttachAsync(
        int processId,
        DebugInitialState initialState,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<DebugProcessInfo>> ListProcessesAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<DebugProcessInfo>>([]);
}
