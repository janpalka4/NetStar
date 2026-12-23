namespace NetStar.Sdk;

/// <summary>
/// Target dock zone for plugin-contributed tool panels.
/// </summary>
public enum UiDockZone
{
    Left,
    Right,
    Bottom,
    Center
}

/// <summary>
/// Stack layout direction for <see cref="UiStack"/>.
/// </summary>
public enum UiOrientation
{
    Horizontal,
    Vertical
}

/// <summary>
/// Alignment values mapped by the UI host.
/// </summary>
public enum UiAlignment
{
    Start,
    Center,
    End,
    Stretch
}

/// <summary>
/// Semantic button style variants matching the host shadcn design system.
/// </summary>
public enum UiButtonVariant
{
    Primary,
    Secondary,
    Ghost,
    Destructive
}

/// <summary>
/// Semantic theme token references for plugin UI elements.
/// Plugins never specify hardcoded colors or UI-framework brushes.
/// </summary>
public enum UiColorToken
{
    Default,
    Muted,
    Primary,
    Destructive,
    SyntaxKeyword,
    SyntaxType,
    SyntaxMethod,
    SyntaxString,
    SyntaxNumber,
    SyntaxComment,
    DiagnosticError,
    DiagnosticWarning,
    DiagnosticInfo
}

/// <summary>
/// Framework-agnostic margin, padding, or border thickness value.
/// </summary>
public readonly record struct UiThickness(double Left, double Top, double Right, double Bottom)
{
    public static UiThickness Zero => new(0, 0, 0, 0);
    public static UiThickness Uniform(double value) => new(value, value, value, value);
    public static UiThickness Symmetric(double horizontal, double vertical) => new(horizontal, vertical, horizontal, vertical);
}

/// <summary>
/// Base class for declarative, UI-framework-agnostic elements produced by plugins.
/// </summary>
public abstract record UiElement(string? Key = null);

public sealed record UiText(
    string Text,
    double FontSize = 12,
    bool Bold = false,
    bool Muted = false,
    UiColorToken Color = UiColorToken.Default,
    bool TrimEllipsis = false,
    bool Wrap = false,
    double? Width = null,
    UiAlignment VerticalAlignment = UiAlignment.Center,
    UiThickness? Margin = null,
    string? Key = null) : UiElement(Key);

public sealed record UiBadge(
    string Text,
    UiColorToken Color = UiColorToken.Default,
    double? Width = null,
    double FontSize = 11,
    string? Key = null) : UiElement(Key);

public sealed record UiButton(
    string Label,
    Func<Task> OnClick,
    UiButtonVariant Variant = UiButtonVariant.Secondary,
    double FontSize = 12,
    UiThickness? Padding = null,
    UiThickness? Margin = null,
    string? Tooltip = null,
    bool IsEnabled = true,
    UiAlignment HorizontalContentAlignment = UiAlignment.Center,
    bool TrimEllipsis = false,
    string? Key = null) : UiElement(Key);

public sealed record UiTextInput(
    string Text = "",
    string? Placeholder = null,
    Action<string>? OnTextChanged = null,
    Func<string, Task>? OnSubmit = null,
    bool IsReadOnly = false,
    UiThickness? Margin = null,
    string? Key = null) : UiElement(Key);

public sealed record UiStack(
    IReadOnlyList<UiElement> Children,
    UiOrientation Orientation = UiOrientation.Vertical,
    double Spacing = 4,
    UiThickness? Margin = null,
    UiAlignment HorizontalAlignment = UiAlignment.Stretch,
    UiAlignment VerticalAlignment = UiAlignment.Stretch,
    string? Key = null) : UiElement(Key);

public sealed record UiGridChild(
    UiElement Element,
    int Column = 0,
    int Row = 0,
    int ColumnSpan = 1,
    int RowSpan = 1);

public sealed record UiGrid(
    IReadOnlyList<string> Columns,
    IReadOnlyList<string> Rows,
    IReadOnlyList<UiGridChild> Children,
    UiThickness? Margin = null,
    string? Key = null) : UiElement(Key);

public sealed record UiBorder(
    UiElement? Child,
    UiThickness? Padding = null,
    UiThickness? BorderThickness = null,
    UiThickness? Margin = null,
    double CornerRadius = 0,
    bool UseCardBackground = false,
    string? Key = null) : UiElement(Key);

public sealed record UiScrollView(
    UiElement Content,
    UiThickness? Padding = null,
    bool HorizontalScroll = false,
    string? Key = null) : UiElement(Key);

public sealed record UiSeparator(
    bool Vertical = false,
    string? Key = null) : UiElement(Key);

public sealed record UiEmptyState(
    string Message,
    string? Key = null) : UiElement(Key);

public sealed record UiSparkline(
    IReadOnlyList<double> Values,
    UiColorToken Color = UiColorToken.Primary,
    double Height = 44,
    double? MinValue = null,
    double? MaxValue = null,
    bool ShowAreaFill = true,
    bool ShowLatestDot = true,
    UiThickness? Margin = null,
    string? Key = null) : UiElement(Key);

/// <summary>
/// Describes a dockable tool panel registered by a plugin.
/// </summary>
public sealed record UiPanelDescriptor(
    string Id,
    string Title,
    UiDockZone DefaultZone,
    bool DefaultVisible,
    Func<IUiPanelHandle, UiElement> ContentFactory);

/// <summary>
/// Describes a menu item contributed by a plugin to a host menu.
/// </summary>
public sealed record UiMenuItemRegistration(
    string Id,
    string MenuPath,
    string Header,
    Func<Task> OnClick,
    string? InputGesture = null);

/// <summary>
/// Describes a file or folder target for a plugin context menu item.
/// </summary>
public sealed record UiFileContext(
    string FullPath,
    bool IsDirectory,
    string? WorkspaceRoot);

/// <summary>
/// Describes a context menu item contributed by a plugin to the Solution Explorer.
/// Items sharing the same <see cref="Group"/> are grouped into a submenu.
/// </summary>
public sealed record UiContextMenuItemRegistration(
    string Id,
    string Header,
    Func<UiFileContext, Task> OnClick,
    string? Group = null,
    Func<UiFileContext, bool>? IsVisible = null,
    Func<UiFileContext, bool>? IsEnabled = null);

/// <summary>
/// Handle allowing a plugin to update and control its registered tool panel.
/// </summary>
public interface IUiPanelHandle
{
    string Id { get; }

    void Show();
    void Hide();
    void Toggle();

    /// <summary>
    /// Replaces the entire panel content tree on the UI thread.
    /// </summary>
    void Update(UiElement content);

    /// <summary>
    /// Re-invokes the panel's <c>ContentFactory</c> and replaces the panel content tree on the UI thread.
    /// </summary>
    void Refresh();

    /// <summary>
    /// Updates the text of a keyed <see cref="UiText"/>, <see cref="UiBadge"/>, or <see cref="UiTextInput"/> in place
    /// without rebuilding the tree or losing keyboard focus.
    /// </summary>
    void SetText(string key, string value, UiColorToken? color = null);

    /// <summary>
    /// Updates the enabled state of a keyed control in place.
    /// </summary>
    void SetEnabled(string key, bool isEnabled);

    /// <summary>
    /// Replaces the children of a keyed <see cref="UiStack"/> container in place without rebuilding sibling controls.
    /// </summary>
    void ReplaceChildren(string key, IReadOnlyList<UiElement> children);

    /// <summary>
    /// Updates the data series of a keyed <see cref="UiSparkline"/> chart in place.
    /// </summary>
    void UpdateSparkline(string key, IReadOnlyList<double> values, double? maxValue = null) { }
}

/// <summary>
/// Host UI service allowing plugins to create dockable panels, contribute menu items,
/// show messages, open files, and control host UI without referencing any UI framework.
/// </summary>
public interface IUiService
{
    IUiPanelHandle RegisterPanel(UiPanelDescriptor descriptor);
    void UnregisterPanel(string panelId);

    void RegisterMenuItem(UiMenuItemRegistration item);
    void UnregisterMenuItem(string itemId);

    void RegisterContextMenuItem(UiContextMenuItemRegistration item) { }
    void UnregisterContextMenuItem(string itemId) { }

    void ShowPanel(string panelId);
    void HidePanel(string panelId);
    void TogglePanel(string panelId);

    void SetStatusMessage(string message);
    void PostToUiThread(Action action);

    Task ShowMessageAsync(string title, string message, CancellationToken cancellationToken = default);
    Task<bool> ShowConfirmAsync(
        string title,
        string message,
        string confirmLabel = "Yes",
        string cancelLabel = "No",
        CancellationToken cancellationToken = default) => Task.FromResult(false);
    Task<string?> ShowPromptAsync(
        string title,
        string message,
        string defaultValue = "",
        string placeholder = "",
        string confirmLabel = "OK",
        string cancelLabel = "Cancel",
        CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
    Task OpenFileAsync(string filePath, int? line = null, CancellationToken cancellationToken = default);
    Task OpenTextDocumentAsync(
        string title,
        string content,
        string? languageId = null,
        CancellationToken cancellationToken = default) => Task.CompletedTask;
    Task SetClipboardTextAsync(string text, CancellationToken cancellationToken = default) => Task.CompletedTask;
}
