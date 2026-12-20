using System.Windows.Input;
using NetStar.Sdk;

namespace NetStar.Avalonia.Commands;

public sealed class IdeCommandAdapter : ICommand
{
    private readonly IIdeCommand _command;

    public event EventHandler? CanExecuteChanged;

    public IdeCommandAdapter(IIdeCommand command)
    {
        _command = command ?? throw new ArgumentNullException(nameof(command));
    }

    public bool CanExecute(object? parameter) => _command.CanExecute(parameter);

    public async void Execute(object? parameter)
    {
        if (!CanExecute(parameter))
        {
            return;
        }

        await _command.ExecuteAsync(parameter).ConfigureAwait(true);
    }

    public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}
