using NetStar.Core.Debug;
using NetStar.Sdk;
using Xunit;

namespace NetStar.Tests;

public sealed class DebugServiceTests
{
    [Fact]
    public async Task Lifecycle_StartPauseStepContinueStop_TransitionsStatesCorrectly()
    {
        var session = new FakeDebugSession();
        var provider = new FakeDebugAdapterProvider(session);
        await using var service = new DebugService();
        service.Register(provider);
        service.SetWorkspaceRoot("/tmp/fake-workspace");

        var states = new List<DebugSessionState>();
        service.StateChanged += (_, s) => states.Add(s);

        var profile = new LaunchProfile { Id = "p1", Name = "Default", ProjectPath = "/tmp/fake-workspace/App.csproj" };
        Assert.True(await service.StartDebuggingAsync(profile, buildFirst: false));
        Assert.Equal(DebugSessionState.Running, service.State);

        session.RaiseEvent(new DebugEvent
        {
            Kind = DebugEventKind.Stopped,
            StopReason = DebugStopReason.Breakpoint,
            ThreadId = 42
        });
        Assert.Equal(DebugSessionState.Paused, service.State);
        Assert.Equal(42, service.ActiveThreadId);

        await service.StepOverAsync();
        Assert.Equal(1, session.StepOverCalls);
        Assert.Equal(DebugSessionState.Running, service.State);

        session.RaiseEvent(new DebugEvent { Kind = DebugEventKind.Stopped, ThreadId = 42 });
        Assert.Equal(DebugSessionState.Paused, service.State);

        await service.ContinueAsync();
        Assert.Equal(1, session.ContinueCalls);
        Assert.Equal(DebugSessionState.Running, service.State);

        await service.StopAsync();
        Assert.Equal(1, session.TerminateCalls);
        Assert.Equal(DebugSessionState.Idle, service.State);

        Assert.Contains(DebugSessionState.Starting, states);
        Assert.Contains(DebugSessionState.Paused, states);
        Assert.Contains(DebugSessionState.Stopping, states);
    }

    [Fact]
    public async Task BreakpointChange_DuringActiveSession_SyncsToSession()
    {
        var session = new FakeDebugSession();
        var provider = new FakeDebugAdapterProvider(session);
        await using var service = new DebugService();
        service.Register(provider);
        service.SetWorkspaceRoot("/tmp/fake-workspace");

        var profile = new LaunchProfile { Id = "p1", Name = "Default" };
        Assert.True(await service.StartDebuggingAsync(profile, buildFirst: false));

        var synced = new TaskCompletionSource<string>();
        session.OnSetBreakpoints = (file, _) => synced.TrySetResult(file);

        service.Breakpoints.ToggleBreakpoint("/tmp/fake-workspace/Program.cs", 12);
        var fileSynced = await synced.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.EndsWith("Program.cs", fileSynced);

        await service.StopAsync();
    }

    [Fact]
    public async Task ExceptionStop_PopulatesCurrentExceptionAndClearsOnContinue()
    {
        var expected = new DebugExceptionInfo(
            ExceptionType: "System.InvalidOperationException",
            Message: "Sequence contains no elements",
            StackTrace: "   at Demo.Program.Main() in /tmp/Demo/Program.cs:line 18",
            InnerExceptionType: "System.ArgumentNullException",
            InnerExceptionMessage: "Value cannot be null",
            VariablesReference: 77,
            EvaluateName: "$exception");

        var session = new FakeDebugSession { ExceptionInfo = expected };
        var provider = new FakeDebugAdapterProvider(session);
        await using var service = new DebugService();
        service.Register(provider);
        service.SetWorkspaceRoot("/tmp/fake-workspace");

        var profile = new LaunchProfile { Id = "p1", Name = "Default" };
        Assert.True(await service.StartDebuggingAsync(profile, buildFirst: false));

        var exceptionReceived = new TaskCompletionSource<DebugExceptionInfo?>();
        service.CurrentExceptionChanged += (_, info) =>
        {
            if (info is not null)
            {
                exceptionReceived.TrySetResult(info);
            }
        };

        session.RaiseEvent(new DebugEvent
        {
            Kind = DebugEventKind.Stopped,
            StopReason = DebugStopReason.Exception,
            ThreadId = 42
        });

        var actual = await exceptionReceived.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(expected, actual);
        Assert.Equal(77, service.CurrentException?.VariablesReference);
        Assert.Equal("$exception", service.CurrentException?.EvaluateName);

        var formatted = StackTraceParser.FormatException(actual!);
        var parsed = StackTraceParser.Parse(formatted);
        Assert.Contains(parsed, e => e.Kind == StackTraceEntryKind.ExceptionHeader && e.ExceptionType == expected.ExceptionType && !e.IsInnerException);
        Assert.Contains(parsed, e => e.Kind == StackTraceEntryKind.ExceptionHeader && e.ExceptionType == expected.InnerExceptionType && e.IsInnerException);
        Assert.Contains(parsed, e => e.Kind == StackTraceEntryKind.Frame && e.FilePath == "/tmp/Demo/Program.cs" && e.Line == 18);

        await service.ContinueAsync();
        Assert.Null(service.CurrentException);

        await service.StopAsync();
    }

    private sealed class FakeDebugAdapterProvider(FakeDebugSession session) : IDebugAdapterProvider
    {
        public string Id => "fake.debug";
        public bool CanHandle(string workspaceRoot) => true;

        public Task<IDebugSession> StartLaunchAsync(
            string workspaceRoot,
            LaunchProfile profile,
            DebugInitialState initialState,
            CancellationToken cancellationToken = default) => Task.FromResult<IDebugSession>(session);

        public Task<IDebugSession> StartAttachAsync(
            int processId,
            DebugInitialState initialState,
            CancellationToken cancellationToken = default) => Task.FromResult<IDebugSession>(session);
    }

    private sealed class FakeDebugSession : IDebugSession
    {
        public int ContinueCalls { get; private set; }
        public int StepOverCalls { get; private set; }
        public int TerminateCalls { get; private set; }
        public DebugExceptionInfo? ExceptionInfo { get; set; }
        public Action<string, IReadOnlyList<BreakpointSpec>>? OnSetBreakpoints { get; set; }

        public event EventHandler<DebugEvent>? EventReceived;

        public void RaiseEvent(DebugEvent e) => EventReceived?.Invoke(this, e);

        public Task ContinueAsync(int? threadId = null, CancellationToken cancellationToken = default)
        {
            ContinueCalls++;
            return Task.CompletedTask;
        }

        public Task PauseAsync(int? threadId = null, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task StepOverAsync(int threadId, CancellationToken cancellationToken = default)
        {
            StepOverCalls++;
            return Task.CompletedTask;
        }

        public Task StepIntoAsync(int threadId, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task StepOutAsync(int threadId, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task RunToCursorAsync(string filePath, int line, int? threadId = null, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<IReadOnlyList<BreakpointStatus>> SetBreakpointsAsync(
            string filePath,
            IReadOnlyList<BreakpointSpec> breakpoints,
            CancellationToken cancellationToken = default)
        {
            OnSetBreakpoints?.Invoke(filePath, breakpoints);
            return Task.FromResult<IReadOnlyList<BreakpointStatus>>(
                breakpoints.Select(b => new BreakpointStatus(b.Id, true, b.Line)).ToList());
        }

        public Task<IReadOnlyList<BreakpointStatus>> SetFunctionBreakpointsAsync(
            IReadOnlyList<FunctionBreakpointSpec> breakpoints,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<BreakpointStatus>>([]);

        public Task SetExceptionFiltersAsync(IReadOnlyCollection<string> enabledFilterIds, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task<IReadOnlyList<DebugThreadInfo>> GetThreadsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<DebugThreadInfo>>([new DebugThreadInfo(42, "Main Thread")]);

        public Task<IReadOnlyList<DebugStackFrame>> GetStackTraceAsync(int threadId, int startFrame = 0, int maxFrames = 100, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<DebugStackFrame>>([]);

        public Task<IReadOnlyList<DebugScope>> GetScopesAsync(int frameId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<DebugScope>>([]);

        public Task<IReadOnlyList<DebugVariable>> GetVariablesAsync(int variablesReference, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<DebugVariable>>([]);

        public Task<DebugVariable?> SetVariableAsync(int variablesReference, string name, string value, CancellationToken cancellationToken = default) =>
            Task.FromResult<DebugVariable?>(null);

        public Task<DebugEvaluateResult> EvaluateAsync(string expression, int? frameId, DebugEvaluateContext context, CancellationToken cancellationToken = default) =>
            Task.FromResult(new DebugEvaluateResult(expression));

        public Task<IReadOnlyList<DebugModuleInfo>> GetModulesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<DebugModuleInfo>>([]);

        public Task<DebugExceptionInfo?> GetExceptionInfoAsync(int threadId, CancellationToken cancellationToken = default) =>
            Task.FromResult(ExceptionInfo);

        public Task TerminateAsync(CancellationToken cancellationToken = default)
        {
            TerminateCalls++;
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
