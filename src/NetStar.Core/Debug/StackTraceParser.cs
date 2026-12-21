using System.Text.RegularExpressions;

namespace NetStar.Core.Debug;

/// <summary>
/// Kinds of lines produced when parsing a .NET stack trace.
/// </summary>
public enum StackTraceEntryKind
{
    ExceptionHeader,
    Frame,
    AsyncBoundary,
    Text
}

/// <summary>
/// A single parsed line from a .NET stack trace.
/// </summary>
public sealed record StackTraceEntry(
    StackTraceEntryKind Kind,
    string RawText,
    string? Method = null,
    string? FilePath = null,
    int? Line = null,
    string? ExceptionType = null,
    string? ExceptionMessage = null,
    bool IsInnerException = false)
{
    public bool HasSourceLocation => !string.IsNullOrWhiteSpace(FilePath) && Line is > 0;
}

/// <summary>
/// Language-agnostic parser for .NET exception stack traces (supports English and Czech formats,
/// Windows/POSIX source paths, inner exceptions, and async state-machine boundaries).
/// </summary>
public static partial class StackTraceParser
{
    public static IReadOnlyList<StackTraceEntry> Parse(string? stackTraceText)
    {
        if (string.IsNullOrWhiteSpace(stackTraceText))
        {
            return [];
        }

        var entries = new List<StackTraceEntry>();
        var lines = stackTraceText.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');

        foreach (var raw in lines)
        {
            var trimmed = raw.Trim();
            if (trimmed.Length == 0)
            {
                continue;
            }

            if (AsyncBoundaryRegex().IsMatch(trimmed))
            {
                entries.Add(new StackTraceEntry(StackTraceEntryKind.AsyncBoundary, trimmed));
                continue;
            }

            var frameMatch = FrameRegex().Match(trimmed);
            if (frameMatch.Success)
            {
                var method = frameMatch.Groups["method"].Value.Trim();
                var file = frameMatch.Groups["file"].Success ? frameMatch.Groups["file"].Value.Trim() : null;
                int? lineNumber = frameMatch.Groups["line"].Success &&
                                  int.TryParse(frameMatch.Groups["line"].Value, out var parsedLine)
                    ? parsedLine
                    : null;

                entries.Add(new StackTraceEntry(
                    Kind: StackTraceEntryKind.Frame,
                    RawText: trimmed,
                    Method: method,
                    FilePath: file,
                    Line: lineNumber));
                continue;
            }

            var innerMatch = InnerExceptionRegex().Match(trimmed);
            if (innerMatch.Success)
            {
                entries.Add(new StackTraceEntry(
                    Kind: StackTraceEntryKind.ExceptionHeader,
                    RawText: trimmed,
                    ExceptionType: innerMatch.Groups["type"].Value.Trim(),
                    ExceptionMessage: innerMatch.Groups["msg"].Value.Trim(),
                    IsInnerException: true));
                continue;
            }

            var headerMatch = ExceptionHeaderRegex().Match(trimmed);
            if (headerMatch.Success)
            {
                entries.Add(new StackTraceEntry(
                    Kind: StackTraceEntryKind.ExceptionHeader,
                    RawText: trimmed,
                    ExceptionType: headerMatch.Groups["type"].Value.Trim(),
                    ExceptionMessage: headerMatch.Groups["msg"].Value.Trim()));
                continue;
            }

            entries.Add(new StackTraceEntry(StackTraceEntryKind.Text, trimmed));
        }

        return entries;
    }

    /// <summary>
    /// Formats a <see cref="DebugExceptionInfo"/> into a standard .NET exception stack trace text
    /// suitable for loading into the Stack Trace Explorer and parsing via <see cref="Parse"/>.
    /// </summary>
    public static string FormatException(NetStar.Sdk.DebugExceptionInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);
        var lines = new List<string>();

        var header = string.IsNullOrWhiteSpace(info.Message)
            ? $"{info.ExceptionType}:"
            : $"{info.ExceptionType}: {info.Message}";
        lines.Add(header);

        if (!string.IsNullOrWhiteSpace(info.InnerExceptionType))
        {
            var inner = string.IsNullOrWhiteSpace(info.InnerExceptionMessage)
                ? $" ---> {info.InnerExceptionType}:"
                : $" ---> {info.InnerExceptionType}: {info.InnerExceptionMessage}";
            lines.Add(inner);
        }

        if (!string.IsNullOrWhiteSpace(info.StackTrace))
        {
            lines.Add(info.StackTrace.Trim());
        }

        return string.Join(Environment.NewLine, lines);
    }

    // Matches: "at Namespace.Type.Method(args) in /path/File.cs:line 42"
    // Also matches Czech localization: "v Namespace.Type.Method(args) v /path/File.cs:řádek 42"
    [GeneratedRegex(
        @"^(?:at|v)\s+(?<method>.+?)(?:\s+(?:in|v)\s+(?<file>(?:[A-Za-z]:\\|\\\\|/).+?):(?:line|řádek)\s+(?<line>\d+))?$",
        RegexOptions.IgnoreCase)]
    private static partial Regex FrameRegex();

    [GeneratedRegex(@"^---\s*End of stack trace|^---\s*Konec trasování zásobníku", RegexOptions.IgnoreCase)]
    private static partial Regex AsyncBoundaryRegex();

    [GeneratedRegex(@"^--->\s*(?<type>[A-Za-z0-9_.`+<>]+(?:Exception|Error)):\s*(?<msg>.*)$")]
    private static partial Regex InnerExceptionRegex();

    [GeneratedRegex(@"^(?:Unhandled exception\.\s*)?(?<type>[A-Za-z0-9_.`+<>]+(?:Exception|Error)):\s*(?<msg>.*)$")]
    private static partial Regex ExceptionHeaderRegex();
}
