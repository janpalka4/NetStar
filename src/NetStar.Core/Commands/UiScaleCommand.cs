using NetStar.Core.Settings;
using NetStar.Sdk;

namespace NetStar.Core.Commands;

public sealed class UiScaleCommand(
    string id,
    string title,
    string? defaultKeyGesture,
    Action<UiSettingsService> action,
    UiSettingsService uiSettings) : IIdeCommand
{
    public string Id { get; } = id;
    public string Title { get; } = title;
    public string? DefaultKeyGesture { get; } = defaultKeyGesture;
    public string? Context => null;

    public bool CanExecute(object? parameter = null) => true;

    public Task ExecuteAsync(object? parameter = null, CancellationToken cancellationToken = default)
    {
        action(uiSettings);
        return Task.CompletedTask;
    }
}
