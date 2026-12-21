using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using NetStar.Core.Debug;
using NetStar.Sdk;

namespace NetStar.Avalonia.Controls.Debug;

/// <summary>
/// Compact, theme-aware Call Stack panel featuring thread selection, Just My Code filtering,
/// Exception Helper banner, active frame arrow indicator, and right-aligned source locations.
/// </summary>
public sealed class DebugCallStackPanel : UserControl
{
    private readonly ComboBox _threadCombo = new() { Classes = { "shadcn" }, MinWidth = 180, Height = 26, FontSize = 11.5 };
    private readonly CheckBox _justMyCodeCheck = new() { Content = new TextBlock { Text = "Just My Code", FontSize = 11.5 }, IsChecked = true, VerticalAlignment = VerticalAlignment.Center };
    private readonly Border _exceptionBanner = new() { IsVisible = false, Padding = new Thickness(10, 6), BorderThickness = new Thickness(0, 0, 0, 1) };
    private readonly TextBlock _exceptionText = new() { FontSize = 11.5, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _sendExceptionToStackTraceBtn = new()
    {
        Content = "Stack Trace Explorer",
        Classes = { "ghost" },
        FontSize = 11,
        Height = 22,
        Padding = new Thickness(8, 1),
        Margin = new Thickness(8, 0, 0, 0),
        VerticalAlignment = VerticalAlignment.Center
    };
    private readonly StackPanel _framesPanel = new() { Spacing = 0 };
    private readonly TextBlock _statusText = new() { Classes = { "muted" }, FontSize = 11.5, Margin = new Thickness(10, 8) };

    private DebugService? _debugService;
    private DebugExceptionInfo? _lastExceptionInfo;
    private bool _suppressThreadSelection;
    private List<FrameItem> _allFrameItems = [];
    private int _selectedFrameId = -1;

    public event EventHandler<(string FilePath, int Line, int Column)>? NavigateRequested;
    public event EventHandler<string>? SendToStackTraceExplorerRequested;

    public DebugCallStackPanel()
    {
        var header = new Border
        {
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(8, 5),
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 10,
                Children =
                {
                    new TextBlock { Text = "Thread:", Classes = { "muted" }, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center },
                    _threadCombo,
                    _justMyCodeCheck
                }
            }
        };
        header.Bind(Border.BorderBrushProperty, header.GetResourceObservable("Theme.Border"));

        _sendExceptionToStackTraceBtn.Click += (_, _) =>
        {
            if (_lastExceptionInfo is not null)
            {
                SendToStackTraceExplorerRequested?.Invoke(this, StackTraceParser.FormatException(_lastExceptionInfo));
            }
        };

        var exceptionDock = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(_sendExceptionToStackTraceBtn, Dock.Right);
        exceptionDock.Children.Add(_sendExceptionToStackTraceBtn);
        exceptionDock.Children.Add(_exceptionText);

        _exceptionBanner.Child = exceptionDock;
        _exceptionBanner.Bind(Border.BackgroundProperty, _exceptionBanner.GetResourceObservable("Token.Debug.ExceptionBackground"));
        _exceptionBanner.Bind(Border.BorderBrushProperty, _exceptionBanner.GetResourceObservable("Theme.Border"));
        _exceptionText.Bind(TextBlock.ForegroundProperty, _exceptionText.GetResourceObservable("Token.Diagnostic.Error"));

        _justMyCodeCheck.IsCheckedChanged += (_, _) => ApplyJustMyCodeFilter();

        _threadCombo.SelectionChanged += async (_, _) =>
        {
            if (_suppressThreadSelection || _threadCombo.SelectedItem is not ThreadItem item)
            {
                return;
            }

            await LoadStackTraceAsync(item.Info.Id);
        };

        var scroller = new ScrollViewer
        {
            Content = new StackPanel { Children = { _statusText, _framesPanel } }
        };

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*") };
        Grid.SetRow(header, 0);
        Grid.SetRow(_exceptionBanner, 1);
        Grid.SetRow(scroller, 2);
        root.Children.Add(header);
        root.Children.Add(_exceptionBanner);
        root.Children.Add(scroller);
        Content = root;

        _statusText.Text = "Not paused.";
    }

    public void Initialize(DebugService debugService)
    {
        if (_debugService is not null)
        {
            _debugService.StateChanged -= OnStateChanged;
            _debugService.EventReceived -= OnDebugEvent;
        }

        _debugService = debugService;
        _debugService.StateChanged += OnStateChanged;
        _debugService.EventReceived += OnDebugEvent;
        Refresh();
    }

    private void OnDebugEvent(object? sender, DebugEvent e)
    {
        if (e.Kind == DebugEventKind.Stopped && e.StopReason == DebugStopReason.Exception)
        {
            Dispatcher.UIThread.Post(ShowExceptionInfoAsync);
        }
        else if (e.Kind is DebugEventKind.Continued or DebugEventKind.Terminated)
        {
            Dispatcher.UIThread.Post(() =>
            {
                _lastExceptionInfo = null;
                _exceptionBanner.IsVisible = false;
            });
        }
    }

    private async void ShowExceptionInfoAsync()
    {
        if (_debugService is null) return;
        var info = await _debugService.GetExceptionInfoAsync();
        if (info is null) return;

        _lastExceptionInfo = info;
        var text = $"Exception: {info.ExceptionType}";
        if (!string.IsNullOrWhiteSpace(info.Message)) text += $" — {info.Message}";
        if (!string.IsNullOrWhiteSpace(info.InnerExceptionType)) text += $"\nInner: {info.InnerExceptionType}: {info.InnerExceptionMessage}";
        _exceptionText.Text = text;
        _exceptionBanner.IsVisible = true;
    }

    private void OnStateChanged(object? sender, DebugSessionState state) =>
        Dispatcher.UIThread.Post(Refresh);

    public async void Refresh()
    {
        if (_debugService is null || _debugService.State != DebugSessionState.Paused)
        {
            _threadCombo.ItemsSource = null;
            _framesPanel.Children.Clear();
            _allFrameItems = [];
            _selectedFrameId = -1;
            _exceptionBanner.IsVisible = false;
            _statusText.IsVisible = true;
            _statusText.Text = _debugService?.State == DebugSessionState.Running ? "Running..." : "Not paused.";
            return;
        }

        try
        {
            var threads = await _debugService.GetThreadsAsync();
            var threadItems = threads.Select(t => new ThreadItem(t)).ToList();
            var targetThreadId = _debugService.ActiveThreadId ?? threadItems.FirstOrDefault()?.Info.Id;

            _suppressThreadSelection = true;
            _threadCombo.ItemsSource = threadItems;
            _threadCombo.SelectedItem = threadItems.FirstOrDefault(t => t.Info.Id == targetThreadId) ?? threadItems.FirstOrDefault();
            _suppressThreadSelection = false;

            if (targetThreadId.HasValue)
            {
                await LoadStackTraceAsync(targetThreadId.Value);
            }
        }
        catch (Exception ex)
        {
            _statusText.IsVisible = true;
            _statusText.Text = ex.Message;
        }
    }

    private async Task LoadStackTraceAsync(int threadId)
    {
        if (_debugService is null) return;
        var frames = await _debugService.GetStackTraceAsync(threadId);
        _allFrameItems = frames.Select(f => new FrameItem(threadId, f)).ToList();
        _selectedFrameId = _allFrameItems.FirstOrDefault()?.Frame.Id ?? -1;
        ApplyJustMyCodeFilter();

        if (_allFrameItems.Count > 0)
        {
            _debugService.SelectActiveFrame(threadId, _allFrameItems[0].Frame);
        }
    }

    private void ApplyJustMyCodeFilter()
    {
        _framesPanel.Children.Clear();
        var jmc = _justMyCodeCheck.IsChecked == true;
        var filtered = jmc
            ? _allFrameItems.Where(f => !f.Frame.IsExternalCode).ToList()
            : _allFrameItems;

        _statusText.IsVisible = filtered.Count == 0;
        if (filtered.Count == 0)
        {
            _statusText.Text = _allFrameItems.Count > 0
                ? "All frames are external code (uncheck Just My Code to view)."
                : "No stack frames.";
            return;
        }

        for (var i = 0; i < filtered.Count; i++)
        {
            var item = filtered[i];
            var isTopFrame = i == 0;
            var isSelected = item.Frame.Id == _selectedFrameId;
            _framesPanel.Children.Add(CreateFrameRow(item, isTopFrame, isSelected));
        }
    }

    private Control CreateFrameRow(FrameItem item, bool isTopFrame, bool isSelected)
    {
        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("20,*,Auto"),
            MinHeight = 26
        };

        var rowBorder = new Border
        {
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(8, 2, 12, 2),
            Child = grid,
            Cursor = new Cursor(StandardCursorType.Hand),
            Background = isSelected ? (ResolveBrush("Theme.Accent") ?? Brushes.Transparent) : Brushes.Transparent
        };
        rowBorder.Bind(Border.BorderBrushProperty, rowBorder.GetResourceObservable("Theme.Border"));

        rowBorder.PointerEntered += (_, _) =>
        {
            if (item.Frame.Id != _selectedFrameId && ResolveBrush("Theme.Secondary") is IBrush hover)
            {
                rowBorder.Background = hover;
            }
        };
        rowBorder.PointerExited += (_, _) =>
        {
            if (item.Frame.Id != _selectedFrameId)
            {
                rowBorder.Background = Brushes.Transparent;
            }
        };
        rowBorder.PointerPressed += (_, _) =>
        {
            _selectedFrameId = item.Frame.Id;
            _debugService?.SelectActiveFrame(item.ThreadId, item.Frame);
            ApplyJustMyCodeFilter();
            if (!string.IsNullOrWhiteSpace(item.Frame.FilePath) && item.Frame.Line is > 0)
            {
                NavigateRequested?.Invoke(this, (item.Frame.FilePath, item.Frame.Line.Value, item.Frame.Column ?? 1));
            }
        };

        // Left active frame arrow (block arrow matching editor gutter)
        if (isSelected || isTopFrame)
        {
            var arrowColor = ResolveBrush(isSelected ? "Editor.ExecutionArrow" : "Theme.MutedForeground") ?? Brushes.Gold;
            var arrow = new global::Avalonia.Controls.Shapes.Path
            {
                Data = Geometry.Parse("M 1,5.5 H 7.5 V 3 L 13,7.5 L 7.5,12 V 9.5 H 1 Z"),
                Width = 11,
                Height = 11,
                Stretch = Stretch.Uniform,
                Fill = arrowColor,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(arrow, 0);
            grid.Children.Add(arrow);
        }

        var methodText = new TextBlock
        {
            Text = item.Frame.Name,
            FontSize = 12,
            FontWeight = isSelected ? FontWeight.Medium : FontWeight.Normal,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        if (item.Frame.IsExternalCode)
        {
            methodText.Classes.Add("muted");
        }
        Grid.SetColumn(methodText, 1);
        grid.Children.Add(methodText);

        var locationStr = !string.IsNullOrWhiteSpace(item.Frame.FilePath) && item.Frame.Line is > 0
            ? $"{Path.GetFileName(item.Frame.FilePath)}:{item.Frame.Line}"
            : item.Frame.ModuleName ?? string.Empty;

        var locText = new TextBlock
        {
            Text = locationStr,
            Classes = { "muted" },
            FontSize = 11.5,
            Margin = new Thickness(12, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(locText, 2);
        grid.Children.Add(locText);

        return rowBorder;
    }

    private static IBrush? ResolveBrush(string key) =>
        Application.Current?.TryFindResource(key, out var value) == true && value is IBrush brush
            ? brush
            : null;

    private sealed record ThreadItem(DebugThreadInfo Info)
    {
        public override string ToString() => $"{Info.Name} (#{Info.Id})";
    }

    private sealed record FrameItem(int ThreadId, DebugStackFrame Frame);
}
