namespace NetStar.Sdk;

/// <summary>
/// Represents a single symbol node in a static call hierarchy tree.
/// </summary>
public sealed record CallHierarchyItem(
    string SymbolId,
    string Name,
    string DisplayName,
    string Kind,
    string FilePath,
    int Line,
    int Column,
    string? ContainerName = null);

/// <summary>
/// A call site location inside a file (1-based line and column).
/// </summary>
public readonly record struct CallSiteLocation(string FilePath, int Line, int Column);

/// <summary>
/// An incoming or outgoing call relationship in a call hierarchy.
/// </summary>
public sealed record CallHierarchyCall(
    CallHierarchyItem Item,
    IReadOnlyList<CallSiteLocation> CallSites);

/// <summary>
/// Language-agnostic contract for static incoming/outgoing call hierarchy analysis.
/// </summary>
public interface ICallHierarchyProvider
{
    string LanguageId { get; }

    Task<CallHierarchyItem?> PrepareAsync(
        IDocument document,
        int position,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<CallHierarchyCall>> GetIncomingCallsAsync(
        CallHierarchyItem item,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<CallHierarchyCall>> GetOutgoingCallsAsync(
        CallHierarchyItem item,
        CancellationToken cancellationToken = default);
}
