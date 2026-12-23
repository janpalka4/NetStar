using NetStar.Sdk;

namespace NetStar.Core.UI;

public sealed record PluginPanelVisibilityRequest(string PanelId, bool? IsVisible);

public sealed record PluginPanelContentUpdate(string PanelId, UiElement Content);

public sealed record PluginPanelTextUpdate(string PanelId, string Key, string Value, UiColorToken? Color);

public sealed record PluginPanelEnabledUpdate(string PanelId, string Key, bool IsEnabled);

public sealed record PluginPanelChildrenUpdate(string PanelId, string Key, IReadOnlyList<UiElement> Children);

public sealed record PluginPanelSparklineUpdate(string PanelId, string Key, IReadOnlyList<double> Values, double? MaxValue);

public sealed record PluginOpenFileRequest(string FilePath, int? Line);

public sealed record PluginOpenTextDocumentRequest(string Title, string Content, string? LanguageId);

public sealed record PluginMessageRequest(string Title, string Message, TaskCompletionSource Completion);

public sealed record PluginConfirmRequest(
    string Title,
    string Message,
    string ConfirmLabel,
    string CancelLabel,
    TaskCompletionSource<bool> Completion);

public sealed record PluginPromptRequest(
    string Title,
    string Message,
    string DefaultValue,
    string Placeholder,
    string ConfirmLabel,
    string CancelLabel,
    TaskCompletionSource<string?> Completion);

public sealed record PluginClipboardRequest(string Text, TaskCompletionSource Completion);

/// <summary>
/// Framework-agnostic host implementation of <see cref="IUiService"/>.
/// Tracks plugin-registered panels and menu items and raises events that the UI host subscribes to.
/// </summary>
public sealed class PluginUiService : IUiService
{
    private readonly Dictionary<string, UiPanelDescriptor> _panels = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, PluginPanelHandle> _handles = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, UiMenuItemRegistration> _menuItems = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, UiContextMenuItemRegistration> _contextMenuItems = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<UiPanelDescriptor> Panels => _panels.Values.ToList();
    public IReadOnlyList<UiMenuItemRegistration> MenuItems => _menuItems.Values.ToList();
    public IReadOnlyList<UiContextMenuItemRegistration> ContextMenuItems => _contextMenuItems.Values.ToList();

    public event EventHandler<UiPanelDescriptor>? PanelRegistered;
    public event EventHandler<string>? PanelUnregistered;
    public event EventHandler<PluginPanelVisibilityRequest>? PanelVisibilityRequested;
    public event EventHandler<PluginPanelContentUpdate>? PanelContentUpdated;
    public event EventHandler<PluginPanelTextUpdate>? PanelElementTextUpdated;
    public event EventHandler<PluginPanelEnabledUpdate>? PanelElementEnabledUpdated;
    public event EventHandler<PluginPanelChildrenUpdate>? PanelContainerChildrenReplaced;
    public event EventHandler<PluginPanelSparklineUpdate>? PanelSparklineUpdated;

    public event EventHandler<UiMenuItemRegistration>? MenuItemRegistered;
    public event EventHandler<string>? MenuItemUnregistered;
    public event EventHandler<UiContextMenuItemRegistration>? ContextMenuItemRegistered;
    public event EventHandler<string>? ContextMenuItemUnregistered;

    public event EventHandler<string>? StatusMessagePosted;
    public event EventHandler<Action>? UiActionPosted;
    public event EventHandler<PluginOpenFileRequest>? OpenFileRequested;
    public event EventHandler<PluginOpenTextDocumentRequest>? OpenTextDocumentRequested;
    public event EventHandler<PluginMessageRequest>? MessageRequested;
    public event EventHandler<PluginConfirmRequest>? ConfirmRequested;
    public event EventHandler<PluginPromptRequest>? PromptRequested;
    public event EventHandler<PluginClipboardRequest>? ClipboardTextRequested;

    public IUiPanelHandle RegisterPanel(UiPanelDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        if (string.IsNullOrWhiteSpace(descriptor.Id))
        {
            throw new ArgumentException("Panel ID must not be empty.", nameof(descriptor));
        }

        _panels[descriptor.Id] = descriptor;
        var handle = new PluginPanelHandle(this, descriptor);
        _handles[descriptor.Id] = handle;

        PanelRegistered?.Invoke(this, descriptor);
        return handle;
    }

    public void UnregisterPanel(string panelId)
    {
        if (string.IsNullOrWhiteSpace(panelId))
        {
            return;
        }

        if (_panels.Remove(panelId))
        {
            _handles.Remove(panelId);
            PanelUnregistered?.Invoke(this, panelId);
        }
    }

    public IUiPanelHandle? GetPanelHandle(string panelId) =>
        _handles.GetValueOrDefault(panelId);

    public void RegisterMenuItem(UiMenuItemRegistration item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (string.IsNullOrWhiteSpace(item.Id))
        {
            throw new ArgumentException("Menu item ID must not be empty.", nameof(item));
        }

        _menuItems[item.Id] = item;
        MenuItemRegistered?.Invoke(this, item);
    }

    public void UnregisterMenuItem(string itemId)
    {
        if (string.IsNullOrWhiteSpace(itemId))
        {
            return;
        }

        if (_menuItems.Remove(itemId))
        {
            MenuItemUnregistered?.Invoke(this, itemId);
        }
    }

    public void RegisterContextMenuItem(UiContextMenuItemRegistration item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (string.IsNullOrWhiteSpace(item.Id))
        {
            throw new ArgumentException("Context menu item ID must not be empty.", nameof(item));
        }

        _contextMenuItems[item.Id] = item;
        ContextMenuItemRegistered?.Invoke(this, item);
    }

    public void UnregisterContextMenuItem(string itemId)
    {
        if (string.IsNullOrWhiteSpace(itemId))
        {
            return;
        }

        if (_contextMenuItems.Remove(itemId))
        {
            ContextMenuItemUnregistered?.Invoke(this, itemId);
        }
    }

    public void ShowPanel(string panelId) =>
        PanelVisibilityRequested?.Invoke(this, new PluginPanelVisibilityRequest(panelId, true));

    public void HidePanel(string panelId) =>
        PanelVisibilityRequested?.Invoke(this, new PluginPanelVisibilityRequest(panelId, false));

    public void TogglePanel(string panelId) =>
        PanelVisibilityRequested?.Invoke(this, new PluginPanelVisibilityRequest(panelId, null));

    public void SetStatusMessage(string message) =>
        StatusMessagePosted?.Invoke(this, message);

    public void PostToUiThread(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        var handler = UiActionPosted;
        if (handler is not null)
        {
            handler.Invoke(this, action);
        }
        else
        {
            action();
        }
    }

    public Task ShowMessageAsync(string title, string message, CancellationToken cancellationToken = default)
    {
        var handler = MessageRequested;
        if (handler is null)
        {
            return Task.CompletedTask;
        }

        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var reg = cancellationToken.Register(() => tcs.TrySetCanceled(cancellationToken));
        handler.Invoke(this, new PluginMessageRequest(title, message, tcs));
        return tcs.Task;
    }

    public Task OpenFileAsync(string filePath, int? line = null, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return Task.CompletedTask;
        }

        OpenFileRequested?.Invoke(this, new PluginOpenFileRequest(filePath, line));
        return Task.CompletedTask;
    }

    public Task<bool> ShowConfirmAsync(
        string title,
        string message,
        string confirmLabel = "Yes",
        string cancelLabel = "No",
        CancellationToken cancellationToken = default)
    {
        var handler = ConfirmRequested;
        if (handler is null)
        {
            return Task.FromResult(false);
        }

        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var reg = cancellationToken.Register(() => tcs.TrySetCanceled(cancellationToken));
        handler.Invoke(this, new PluginConfirmRequest(title, message, confirmLabel, cancelLabel, tcs));
        return tcs.Task;
    }

    public Task<string?> ShowPromptAsync(
        string title,
        string message,
        string defaultValue = "",
        string placeholder = "",
        string confirmLabel = "OK",
        string cancelLabel = "Cancel",
        CancellationToken cancellationToken = default)
    {
        var handler = PromptRequested;
        if (handler is null)
        {
            return Task.FromResult<string?>(null);
        }

        var tcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var reg = cancellationToken.Register(() => tcs.TrySetCanceled(cancellationToken));
        handler.Invoke(this, new PluginPromptRequest(title, message, defaultValue, placeholder, confirmLabel, cancelLabel, tcs));
        return tcs.Task;
    }

    public Task OpenTextDocumentAsync(
        string title,
        string content,
        string? languageId = null,
        CancellationToken cancellationToken = default)
    {
        OpenTextDocumentRequested?.Invoke(this, new PluginOpenTextDocumentRequest(title, content, languageId));
        return Task.CompletedTask;
    }

    public Task SetClipboardTextAsync(string text, CancellationToken cancellationToken = default)
    {
        var handler = ClipboardTextRequested;
        if (handler is null)
        {
            return Task.CompletedTask;
        }

        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var reg = cancellationToken.Register(() => tcs.TrySetCanceled(cancellationToken));
        handler.Invoke(this, new PluginClipboardRequest(text, tcs));
        return tcs.Task;
    }

    internal void RaiseContentUpdated(string panelId, UiElement content) =>
        PanelContentUpdated?.Invoke(this, new PluginPanelContentUpdate(panelId, content));

    internal void RaiseTextUpdated(string panelId, string key, string value, UiColorToken? color) =>
        PanelElementTextUpdated?.Invoke(this, new PluginPanelTextUpdate(panelId, key, value, color));

    internal void RaiseEnabledUpdated(string panelId, string key, bool isEnabled) =>
        PanelElementEnabledUpdated?.Invoke(this, new PluginPanelEnabledUpdate(panelId, key, isEnabled));

    internal void RaiseChildrenReplaced(string panelId, string key, IReadOnlyList<UiElement> children) =>
        PanelContainerChildrenReplaced?.Invoke(this, new PluginPanelChildrenUpdate(panelId, key, children));

    internal void RaiseSparklineUpdated(string panelId, string key, IReadOnlyList<double> values, double? maxValue) =>
        PanelSparklineUpdated?.Invoke(this, new PluginPanelSparklineUpdate(panelId, key, values, maxValue));

    private sealed class PluginPanelHandle(PluginUiService owner, UiPanelDescriptor descriptor) : IUiPanelHandle
    {
        public string Id => descriptor.Id;

        public void Show() => owner.ShowPanel(Id);
        public void Hide() => owner.HidePanel(Id);
        public void Toggle() => owner.TogglePanel(Id);

        public void Update(UiElement content)
        {
            ArgumentNullException.ThrowIfNull(content);
            owner.RaiseContentUpdated(Id, content);
        }

        public void Refresh()
        {
            var element = descriptor.ContentFactory(this);
            owner.RaiseContentUpdated(Id, element);
        }

        public void SetText(string key, string value, UiColorToken? color = null)
        {
            if (!string.IsNullOrWhiteSpace(key))
            {
                owner.RaiseTextUpdated(Id, key, value, color);
            }
        }

        public void SetEnabled(string key, bool isEnabled)
        {
            if (!string.IsNullOrWhiteSpace(key))
            {
                owner.RaiseEnabledUpdated(Id, key, isEnabled);
            }
        }

        public void ReplaceChildren(string key, IReadOnlyList<UiElement> children)
        {
            ArgumentNullException.ThrowIfNull(children);
            if (!string.IsNullOrWhiteSpace(key))
            {
                owner.RaiseChildrenReplaced(Id, key, children);
            }
        }

        public void UpdateSparkline(string key, IReadOnlyList<double> values, double? maxValue = null)
        {
            ArgumentNullException.ThrowIfNull(values);
            if (!string.IsNullOrWhiteSpace(key))
            {
                owner.RaiseSparklineUpdated(Id, key, values, maxValue);
            }
        }
    }
}
