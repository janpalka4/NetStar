using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using NetStar.Avalonia.Localization;
using NetStar.Core.Settings;
using NetStar.Core.Terminal;
using NetStar.Sdk;

namespace NetStar.Avalonia.Controls;

public partial class TerminalControl : UserControl, IDisposable
{
    private sealed class TerminalInstance(
        int number,
        TerminalSession session,
        TerminalViewControl view)
    {
        public int Number { get; } = number;
        public TerminalSession Session { get; } = session;
        public TerminalViewControl View { get; } = view;
        public string DisplayTitle { get; set; } = string.Empty;
        public Border? TabContainer { get; set; }
        public TextBlock? TabTitleText { get; set; }
    }

    private readonly List<TerminalInstance> _instances = [];
    private TerminalInstance? _activeInstance;
    private int _nextNumber = 1;

    private UiSettingsService? _uiSettings;
    private IThemeService? _themeService;
    private string? _workingDirectory;
    private bool _disposed;

    public int InstanceCount => _instances.Count;
    public event EventHandler<(string FilePath, int Line, int Column)>? FileLinkClicked;

    public TerminalControl()
    {
        InitializeComponent();
        Loc.LanguageChanged += OnLanguageChanged;
        Loaded += OnTerminalLoaded;
        ApplyLocalization();
    }

    public void Initialize(UiSettingsService uiSettings, IThemeService? themeService = null)
    {
        _uiSettings = uiSettings;
        _themeService = themeService;

        foreach (var instance in _instances)
        {
            instance.View.Attach(instance.Session, uiSettings, themeService);
        }
    }

    public void EnsureStarted(string? workingDirectory = null)
    {
        if (!string.IsNullOrWhiteSpace(workingDirectory))
        {
            _workingDirectory = workingDirectory;
        }

        if (_instances.Count == 0)
        {
            CreateNewTab(_workingDirectory, focus: false);
            return;
        }

        var active = _activeInstance ?? _instances[0];
        if (!active.Session.IsRunning)
        {
            StartSession(active, _workingDirectory);
        }
    }

    public void SetWorkingDirectory(string? workingDirectory)
    {
        if (string.Equals(_workingDirectory, workingDirectory, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _workingDirectory = workingDirectory;
        foreach (var inst in _instances)
        {
            inst.View.WorkingDirectory = workingDirectory;
        }

        if (_instances.Count == 1 && _activeInstance is not null && !_activeInstance.Session.IsRunning)
        {
            StartSession(_activeInstance, _workingDirectory);
        }
    }

    public void FocusInput()
    {
        Dispatcher.UIThread.Post(() => _activeInstance?.View.Focus());
    }

    private void OnTerminalLoaded(object? sender, RoutedEventArgs e)
    {
        EnsureStarted(_workingDirectory);
        FocusInput();
    }

    private void OnTerminalSurfacePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        EnsureStarted(_workingDirectory);
        _activeInstance?.View.Focus();
    }

    private TerminalInstance CreateNewTab(string? workingDirectory, bool focus)
    {
        var session = new TerminalSession();
        var view = new TerminalViewControl { WorkingDirectory = workingDirectory };
        view.FileLinkClicked += (_, target) => FileLinkClicked?.Invoke(this, target);
        var instance = new TerminalInstance(_nextNumber++, session, view);

        if (_uiSettings is not null)
        {
            view.Attach(session, _uiSettings, _themeService);
        }

        session.TitleChanged += (_, title) => OnSessionTitleChanged(instance, title);
        session.Exited += (_, exitCode) => OnSessionExited(instance, exitCode);

        var shellName = Path.GetFileName(TerminalSession.ResolveDefaultShell());
        instance.DisplayTitle = Loc.Format("terminal.tabTitle", shellName, instance.Number);

        _instances.Add(instance);
        AddTabVisual(instance);
        StartSession(instance, workingDirectory);
        ActivateTab(instance, focus);
        return instance;
    }

    private void AddTabVisual(TerminalInstance instance)
    {
        var titleBlock = new TextBlock
        {
            Text = instance.DisplayTitle,
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
            MaxWidth = 180,
            TextTrimming = TextTrimming.CharacterEllipsis
        };

        var closeButton = new Button
        {
            Classes = { "ghost" },
            Padding = new Thickness(4, 0),
            Margin = new Thickness(4, 0, 0, 0),
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
            Content = new TextBlock { Text = "×", VerticalAlignment = VerticalAlignment.Center }
        };
        ToolTip.SetTip(closeButton, Loc.Get("terminal.closeTab"));
        closeButton.Click += (_, e) =>
        {
            e.Handled = true;
            CloseTab(instance);
        };

        var content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { titleBlock, closeButton }
        };

        var tab = new Border
        {
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(8, 2, 4, 2),
            BorderThickness = new Thickness(1),
            Cursor = new Cursor(StandardCursorType.Hand),
            Child = content
        };
        tab.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(tab).Properties.IsLeftButtonPressed)
            {
                ActivateTab(instance, focus: true);
                e.Handled = true;
            }
        };

        instance.TabContainer = tab;
        instance.TabTitleText = titleBlock;
        TabStripPanel.Children.Add(tab);
    }

    private void ActivateTab(TerminalInstance instance, bool focus)
    {
        _activeInstance = instance;
        TerminalHostBorder.Child = instance.View;
        UpdateTabSelectionVisuals();

        if (focus)
        {
            Dispatcher.UIThread.Post(() => instance.View.Focus());
        }
    }

    private void CloseTab(TerminalInstance instance)
    {
        var idx = _instances.IndexOf(instance);
        if (idx < 0)
        {
            return;
        }

        _instances.RemoveAt(idx);
        if (instance.TabContainer is not null)
        {
            TabStripPanel.Children.Remove(instance.TabContainer);
        }

        instance.Session.Dispose();
        instance.View.Dispose();

        if (_activeInstance == instance)
        {
            if (_instances.Count > 0)
            {
                var nextIdx = Math.Clamp(idx, 0, _instances.Count - 1);
                ActivateTab(_instances[nextIdx], focus: true);
            }
            else
            {
                _activeInstance = null;
                TerminalHostBorder.Child = null;
            }
        }

        UpdateTabSelectionVisuals();
    }

    private void UpdateTabSelectionVisuals()
    {
        foreach (var inst in _instances)
        {
            if (inst.TabContainer is null || inst.TabTitleText is null)
            {
                continue;
            }

            var isActive = inst == _activeInstance;
            if (isActive)
            {
                inst.TabContainer.Bind(Border.BackgroundProperty, inst.TabContainer.GetResourceObservable("Theme.Secondary"));
                inst.TabContainer.Bind(Border.BorderBrushProperty, inst.TabContainer.GetResourceObservable("Theme.Border"));
                inst.TabTitleText.Bind(TextBlock.ForegroundProperty, inst.TabTitleText.GetResourceObservable("Theme.SecondaryForeground"));
                inst.TabTitleText.FontWeight = FontWeight.Medium;
            }
            else
            {
                inst.TabContainer.Background = Brushes.Transparent;
                inst.TabContainer.BorderBrush = Brushes.Transparent;
                inst.TabTitleText.Bind(TextBlock.ForegroundProperty, inst.TabTitleText.GetResourceObservable("Theme.MutedForeground"));
                inst.TabTitleText.FontWeight = FontWeight.Normal;
            }
        }
    }

    private void StartSession(TerminalInstance instance, string? workingDirectory)
    {
        try
        {
            instance.Session.Start(workingDirectory, rows: instance.View.GridRows, cols: instance.View.GridCols);
            var shellName = Path.GetFileName(instance.Session.ShellPath);
            if (!string.IsNullOrWhiteSpace(shellName))
            {
                instance.DisplayTitle = Loc.Format("terminal.tabTitle", shellName, instance.Number);
                if (instance.TabTitleText is not null)
                {
                    instance.TabTitleText.Text = instance.DisplayTitle;
                }
            }

            instance.View.ScrollToBottom();
            instance.View.ClearSelection();
        }
        catch (Exception ex)
        {
            instance.Session.Screen.Write($"\u001b[31m{Loc.Format("terminal.startError", ex.Message)}\u001b[0m\r\n");
            instance.View.InvalidateVisual();
        }
    }

    private void OnSessionTitleChanged(TerminalInstance instance, string title)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (!_disposed && !string.IsNullOrWhiteSpace(title) && instance.TabTitleText is not null)
            {
                instance.DisplayTitle = title;
                instance.TabTitleText.Text = title;
                if (instance.TabContainer is not null)
                {
                    ToolTip.SetTip(instance.TabContainer, title);
                }
            }
        });
    }

    private void OnSessionExited(TerminalInstance instance, int? exitCode)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (!_disposed)
            {
                var codeText = exitCode?.ToString() ?? "?";
                var msg = Loc.Format("terminal.exited", codeText);
                var color = exitCode is 0 ? "90" : "31";
                instance.Session.Screen.Write($"\r\n\u001b[{color}m{msg}\u001b[0m\r\n");
                instance.View.InvalidateVisual();
            }
        });
    }

    private void OnNewTabClicked(object? sender, RoutedEventArgs e)
    {
        CreateNewTab(_workingDirectory, focus: true);
    }

    private void OnClearClicked(object? sender, RoutedEventArgs e)
    {
        if (_activeInstance is null)
        {
            return;
        }

        _activeInstance.Session.Clear();
        _activeInstance.View.ScrollToBottom();
        _activeInstance.View.Focus();
    }

    private void OnRestartClicked(object? sender, RoutedEventArgs e)
    {
        if (_activeInstance is null)
        {
            CreateNewTab(_workingDirectory, focus: true);
            return;
        }

        StartSession(_activeInstance, _workingDirectory);
        _activeInstance.View.Focus();
    }

    private void OnLanguageChanged(object? sender, string languageCode) =>
        Dispatcher.UIThread.Post(ApplyLocalization);

    private void ApplyLocalization()
    {
        ClearButtonText.Text = Loc.Get("terminal.clear");
        RestartButtonText.Text = Loc.Get("terminal.restart");
        ToolTip.SetTip(NewTabButton, Loc.Get("terminal.newTab"));
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Loaded -= OnTerminalLoaded;
        Loc.LanguageChanged -= OnLanguageChanged;

        foreach (var instance in _instances)
        {
            instance.View.Dispose();
            instance.Session.Dispose();
        }

        _instances.Clear();
        _activeInstance = null;
    }
}
