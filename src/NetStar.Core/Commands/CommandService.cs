using NetStar.Sdk;

namespace NetStar.Core.Commands;

public sealed class CommandService : ICommandService
{
    private readonly Dictionary<string, IIdeCommand> _commands = new(StringComparer.Ordinal);

    public IReadOnlyCollection<IIdeCommand> Commands => _commands.Values;

    public void Register(IIdeCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        _commands[command.Id] = command;
    }

    public IIdeCommand? Find(string id) =>
        _commands.GetValueOrDefault(id);

    public async Task<bool> ExecuteAsync(string id, object? parameter = null, CancellationToken cancellationToken = default)
    {
        if (!_commands.TryGetValue(id, out var command) || !command.CanExecute(parameter))
        {
            return false;
        }

        await command.ExecuteAsync(parameter, cancellationToken).ConfigureAwait(false);
        return true;
    }
}
