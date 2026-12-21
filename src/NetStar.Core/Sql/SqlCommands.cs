using NetStar.Sdk;

namespace NetStar.Core.Sql;

public sealed class SqlActionCommand(
    string id,
    string title,
    string? defaultKeyGesture,
    Func<CancellationToken, Task> action,
    Func<bool>? canExecute = null) : IIdeCommand
{
    public string Id { get; } = id;
    public string Title { get; } = title;
    public string? DefaultKeyGesture { get; } = defaultKeyGesture;
    public string? Context => "sql";

    public bool CanExecute(object? parameter = null) => canExecute?.Invoke() ?? true;
    public Task ExecuteAsync(object? parameter = null, CancellationToken cancellationToken = default) => action(cancellationToken);
}

public static class SqlCommandIds
{
    public const string NewConnection = "sql.newConnection";
    public const string RefreshExplorer = "sql.refreshExplorer";
    public const string NewQuery = "sql.newQuery";
    public const string ExecuteQuery = "sql.executeQuery";
    public const string ExplainQuery = "sql.explainQuery";
    public const string Commit = "sql.commit";
    public const string Rollback = "sql.rollback";
    public const string ExportCsv = "sql.exportCsv";
    public const string ExportJson = "sql.exportJson";
    public const string ShowErDiagram = "sql.showErDiagram";
    public const string CompareSchemas = "sql.compareSchemas";
    public const string CompareData = "sql.compareData";
}
