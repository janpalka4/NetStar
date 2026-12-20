namespace NetStar.Sdk;

public interface IIdeCommand
{
    string Id { get; }
    string Title { get; }
    string? DefaultKeyGesture { get; }
    string? Context { get; }

    bool CanExecute(object? parameter = null);
    Task ExecuteAsync(object? parameter = null, CancellationToken cancellationToken = default);
}

public interface ICommandService
{
    IReadOnlyCollection<IIdeCommand> Commands { get; }

    void Register(IIdeCommand command);
    IIdeCommand? Find(string id);
    Task<bool> ExecuteAsync(string id, object? parameter = null, CancellationToken cancellationToken = default);
}
