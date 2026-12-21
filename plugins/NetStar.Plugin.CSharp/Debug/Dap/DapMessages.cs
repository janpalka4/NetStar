using System.Text.Json;
using System.Text.Json.Serialization;

namespace NetStar.Plugin.CSharp.Debug.Dap;

/// <summary>
/// Exception thrown when a DAP adapter returns <c>success: false</c> for a request.
/// </summary>
public sealed class DapProtocolException(string command, string message) : Exception($"DAP '{command}' failed: {message}")
{
    public string Command { get; } = command;
}

/// <summary>
/// Raw DAP event dispatched by <see cref="DapTransport"/>.
/// </summary>
public sealed record DapEvent(string EventName, JsonElement? Body);

internal static class DapJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };
}

internal sealed class DapInitializeRequestArgs
{
    public string ClientId { get; init; } = "netstar";
    public string ClientName { get; init; } = "NetStar IDE";
    public string AdapterId { get; init; } = "coreclr";
    public bool LinesStartAt1 { get; init; } = true;
    public bool ColumnsStartAt1 { get; init; } = true;
    public string PathFormat { get; init; } = "path";
    public bool SupportsVariableType { get; init; } = true;
    public bool SupportsRunInTerminalRequest { get; init; }
}

internal sealed class DapSource
{
    public string? Name { get; set; }
    public string? Path { get; set; }
}

internal sealed class DapSourceBreakpoint
{
    public int Line { get; init; }
    public int? Column { get; init; }
    public string? Condition { get; init; }
    public string? HitCondition { get; init; }
    public string? LogMessage { get; init; }
}

internal sealed class DapFunctionBreakpoint
{
    public required string Name { get; init; }
    public string? Condition { get; init; }
}

internal sealed class DapBreakpoint
{
    public int? Id { get; set; }
    public bool Verified { get; set; }
    public string? Message { get; set; }
    public int? Line { get; set; }
    public DapSource? Source { get; set; }
}

internal sealed class DapSetBreakpointsResponseBody
{
    public List<DapBreakpoint> Breakpoints { get; set; } = [];
}

internal sealed class DapThread
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
}

internal sealed class DapThreadsResponseBody
{
    public List<DapThread> Threads { get; set; } = [];
}

internal sealed class DapStackFrame
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public DapSource? Source { get; set; }
    public int Line { get; set; }
    public int Column { get; set; }
    public string? PresentationHint { get; set; }
    public string? ModuleId { get; set; }
}

internal sealed class DapStackTraceResponseBody
{
    public List<DapStackFrame> StackFrames { get; set; } = [];
}

internal sealed class DapScope
{
    public string Name { get; set; } = string.Empty;
    public int VariablesReference { get; set; }
    public bool Expensive { get; set; }
}

internal sealed class DapScopesResponseBody
{
    public List<DapScope> Scopes { get; set; } = [];
}

internal sealed class DapVariable
{
    public string Name { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
    public string? Type { get; set; }
    public string? EvaluateName { get; set; }
    public int VariablesReference { get; set; }
}

internal sealed class DapVariablesResponseBody
{
    public List<DapVariable> Variables { get; set; } = [];
}

internal sealed class DapSetVariableResponseBody
{
    public string Value { get; set; } = string.Empty;
    public string? Type { get; set; }
    public int VariablesReference { get; set; }
}

internal sealed class DapEvaluateResponseBody
{
    public string Result { get; set; } = string.Empty;
    public string? Type { get; set; }
    public int VariablesReference { get; set; }
}

internal sealed class DapModule
{
    public string Name { get; set; } = string.Empty;
    public string? Path { get; set; }
    public string? SymbolStatus { get; set; }
    public string? Version { get; set; }
    public bool? IsOptimized { get; set; }
}

internal sealed class DapModulesResponseBody
{
    public List<DapModule> Modules { get; set; } = [];
}

internal sealed class DapExceptionDetails
{
    public string? Message { get; set; }
    public string? TypeName { get; set; }
    public string? StackTrace { get; set; }
    public List<DapExceptionDetails>? InnerException { get; set; }
}

internal sealed class DapExceptionInfoResponseBody
{
    public string? ExceptionId { get; set; }
    public string? Description { get; set; }
    public DapExceptionDetails? Details { get; set; }
}
