namespace NetStar.Sdk;

public enum BackgroundTaskState
{
    Running,
    Completed,
    Failed,
    Cancelled
}

public sealed record BackgroundTaskInfo(
    string Id,
    string Title,
    string? Detail = null,
    int? Completed = null,
    int? Total = null,
    BackgroundTaskState State = BackgroundTaskState.Running);

/// <summary>
/// Služba pro hlášení úloh na pozadí (např. Roslyn analýza řešení) do stavového řádku IDE.
/// </summary>
public interface IBackgroundTaskService
{
    IReadOnlyList<BackgroundTaskInfo> ActiveTasks { get; }
    event EventHandler<IReadOnlyList<BackgroundTaskInfo>>? TasksChanged;

    void Report(BackgroundTaskInfo task);
    void Complete(string taskId, string? detail = null);
    void Fail(string taskId, string? detail = null);
    void Cancel(string taskId);
}
