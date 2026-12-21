using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using NetStar.Core.Debug;
using NetStar.Sdk;

namespace NetStar.Avalonia.Controls.Debug;

/// <summary>
/// Interactive in-tree Exception Helper overlay anchored strictly below (or above) the paused exception line.
/// Hosted inside the editor's overlay <see cref="Canvas"/> so it inherits all shadcn theme resources and
/// styles directly, has no native popup corner artifacts, and receives pointer/keyboard input reliably on all platforms.
/// </summary>
public sealed class DebugExceptionHelperPopup : UserControl
{
    private readonly Border _card;
    private readonly Border _headerBorder;
    private readonly Border _footerBorder;
    private readonly TextBlock _typeText = new()
    {
        FontSize = 12.5,
        FontWeight = FontWeight.SemiBold,
        VerticalAlignment = VerticalAlignment.Center,
        TextTrimming = TextTrimming.CharacterEllipsis
    };
    private readonly global::Avalonia.Controls.Shapes.Path _headerIcon = new()
    {
        Data = Geometry.Parse("M 8,1.5 A 6.5,6.5 0 1 0 8,14.5 A 6.5,6.5 0 1 0 8,1.5 Z M 5.5,5.5 L 10.5,10.5 M 10.5,5.5 L 5.5,10.5"),
        Width = 14,
        Height = 14,
        Stretch = Stretch.Uniform,
        StrokeThickness = 1.5,
        StrokeLineCap = PenLineCap.Round,
        Fill = Brushes.Transparent,
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(0, 0, 7, 0)
    };
    private readonly TextBlock _messageText = new()
    {
        FontSize = 12,
        TextWrapping = TextWrapping.Wrap,
        LineHeight = 17,
        MaxHeight = 88
    };
    private readonly TextBlock _innerExceptionText = new()
    {
        FontSize = 11,
        TextWrapping = TextWrapping.Wrap,
        IsVisible = false,
        Margin = new Thickness(0, 4, 0, 0)
    };
    private readonly Button _toggleObjectBtn = new()
    {
        Content = "▸ Inspect exception object",
        Classes = { "ghost" },
        FontSize = 11.5,
        Padding = new Thickness(8, 4),
        CornerRadius = new CornerRadius(4),
        HorizontalAlignment = HorizontalAlignment.Left,
        HorizontalContentAlignment = HorizontalAlignment.Left,
        VerticalContentAlignment = VerticalAlignment.Center
    };
    private readonly Border _objectContainer = new()
    {
        IsVisible = false,
        BorderThickness = new Thickness(0, 1, 0, 0),
        Margin = new Thickness(0, 4, 0, 0)
    };
    private readonly DebugObjectTreeView _objectTree = new();
    private readonly Button _sendToStackTraceBtn = new()
    {
        Content = "Send to Stack Trace Explorer",
        Classes = { "primary" },
        FontSize = 11.5,
        Padding = new Thickness(12, 5),
        CornerRadius = new CornerRadius(5),
        VerticalAlignment = VerticalAlignment.Center,
        HorizontalContentAlignment = HorizontalAlignment.Center,
        VerticalContentAlignment = VerticalAlignment.Center
    };
    private readonly Button _closeBtn = new()
    {
        Content = "×",
        Classes = { "ghost" },
        FontSize = 15,
        Width = 24,
        Height = 24,
        Padding = new Thickness(0),
        CornerRadius = new CornerRadius(4),
        VerticalAlignment = VerticalAlignment.Center,
        HorizontalContentAlignment = HorizontalAlignment.Center,
        VerticalContentAlignment = VerticalAlignment.Center
    };

    private DebugService? _debugService;
    private DebugExceptionInfo? _currentException;
    private bool _isObjectExpanded;
    private bool _isObjectLoaded;

    public bool IsOpen => IsVisible;
    public int? ExceptionLine { get; private set; }
    public event EventHandler<string>? SendToStackTraceExplorerRequested;
    public event EventHandler? LayoutUpdatedRequested;

    public DebugExceptionHelperPopup()
    {
        IsVisible = false;
        MinWidth = 380;
        MaxWidth = 540;

        _closeBtn.Click += (_, _) => Hide();
        _toggleObjectBtn.Click += async (_, _) => await ToggleObjectInspectionAsync();
        _sendToStackTraceBtn.Click += (_, _) =>
        {
            if (_currentException is null)
            {
                return;
            }

            var formatted = StackTraceParser.FormatException(_currentException);
            Hide();
            SendToStackTraceExplorerRequested?.Invoke(this, formatted);
        };

        var titleStack = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _headerIcon, _typeText }
        };

        var headerDock = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(_closeBtn, Dock.Right);
        headerDock.Children.Add(_closeBtn);
        headerDock.Children.Add(titleStack);

        _headerBorder = new Border
        {
            Padding = new Thickness(12, 7),
            BorderThickness = new Thickness(0, 0, 0, 1),
            CornerRadius = new CornerRadius(5, 5, 0, 0),
            Child = headerDock
        };

        var objectScroller = new ScrollViewer
        {
            Content = _objectTree,
            MaxHeight = 240,
            Background = Brushes.Transparent,
            AllowAutoHide = false,
            Padding = new Thickness(0, 2, 0, 4),
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        _objectContainer.Child = objectScroller;

        var messagePanel = new StackPanel
        {
            Spacing = 2,
            Margin = new Thickness(12, 10, 12, 4),
            Children =
            {
                _messageText,
                _innerExceptionText
            }
        };

        var toggleHost = new Border
        {
            Margin = new Thickness(6, 2, 6, 4),
            Child = _toggleObjectBtn
        };

        var bodyGrid = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*") };
        Grid.SetRow(messagePanel, 0);
        Grid.SetRow(toggleHost, 1);
        Grid.SetRow(_objectContainer, 2);
        bodyGrid.Children.Add(messagePanel);
        bodyGrid.Children.Add(toggleHost);
        bodyGrid.Children.Add(_objectContainer);

        var footerDock = new DockPanel { LastChildFill = false };
        DockPanel.SetDock(_sendToStackTraceBtn, Dock.Right);
        footerDock.Children.Add(_sendToStackTraceBtn);

        _footerBorder = new Border
        {
            Padding = new Thickness(12, 8),
            BorderThickness = new Thickness(0, 1, 0, 0),
            CornerRadius = new CornerRadius(0, 0, 5, 5),
            Child = footerDock
        };

        var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto") };
        Grid.SetRow(_headerBorder, 0);
        Grid.SetRow(bodyGrid, 1);
        Grid.SetRow(_footerBorder, 2);
        grid.Children.Add(_headerBorder);
        grid.Children.Add(bodyGrid);
        grid.Children.Add(_footerBorder);

        _card = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            BoxShadow = BoxShadows.Parse("0 8 24 0 #40000000"),
            Child = grid
        };
        _card.PointerWheelChanged += (_, e) => e.Handled = true;

        // Bind strictly to semantic shadcn theme tokens so live theme switching updates the overlay immediately.
        _card.Bind(Border.BackgroundProperty, _card.GetResourceObservable("Theme.Popover"));
        _card.Bind(Border.BorderBrushProperty, _card.GetResourceObservable("Theme.Border"));
        _headerBorder.Bind(Border.BackgroundProperty, _headerBorder.GetResourceObservable("Token.Debug.ExceptionBackground"));
        _headerBorder.Bind(Border.BorderBrushProperty, _headerBorder.GetResourceObservable("Theme.Border"));
        _headerIcon.Bind(global::Avalonia.Controls.Shapes.Shape.StrokeProperty, _headerIcon.GetResourceObservable("Token.Diagnostic.Error"));
        _footerBorder.Bind(Border.BackgroundProperty, _footerBorder.GetResourceObservable("Theme.Card"));
        _footerBorder.Bind(Border.BorderBrushProperty, _footerBorder.GetResourceObservable("Theme.Border"));
        _objectContainer.Bind(Border.BorderBrushProperty, _objectContainer.GetResourceObservable("Theme.Border"));
        _typeText.Bind(TextBlock.ForegroundProperty, _typeText.GetResourceObservable("Token.Diagnostic.Error"));
        _messageText.Bind(TextBlock.ForegroundProperty, _messageText.GetResourceObservable("Theme.PopoverForeground"));
        _innerExceptionText.Bind(TextBlock.ForegroundProperty, _innerExceptionText.GetResourceObservable("Theme.MutedForeground"));
        _closeBtn.Bind(Button.ForegroundProperty, _closeBtn.GetResourceObservable("Theme.MutedForeground"));
        _toggleObjectBtn.Bind(Button.ForegroundProperty, _toggleObjectBtn.GetResourceObservable("Theme.Foreground"));

        Content = _card;
        SizeChanged += (_, _) => LayoutUpdatedRequested?.Invoke(this, EventArgs.Empty);
    }

    public void Show(DebugService debugService, DebugExceptionInfo info, int line)
    {
        _debugService = debugService;
        _currentException = info;
        ExceptionLine = line;
        _isObjectExpanded = false;
        _isObjectLoaded = false;

        _typeText.Text = info.ExceptionType;
        _messageText.Text = string.IsNullOrWhiteSpace(info.Message)
            ? "(no exception message)"
            : info.Message;

        if (!string.IsNullOrWhiteSpace(info.InnerExceptionType))
        {
            _innerExceptionText.Text = string.IsNullOrWhiteSpace(info.InnerExceptionMessage)
                ? $"Inner: {info.InnerExceptionType}"
                : $"Inner: {info.InnerExceptionType}: {info.InnerExceptionMessage}";
            _innerExceptionText.IsVisible = true;
        }
        else
        {
            _innerExceptionText.IsVisible = false;
        }

        _objectContainer.IsVisible = false;
        _toggleObjectBtn.Content = "▸ Inspect exception object";
        _sendToStackTraceBtn.IsEnabled = !string.IsNullOrWhiteSpace(info.StackTrace) || !string.IsNullOrWhiteSpace(info.ExceptionType);

        IsVisible = true;
        LayoutUpdatedRequested?.Invoke(this, EventArgs.Empty);
    }

    public void PositionRelativeToLine(
        double lineLeftX,
        double lineTopY,
        double lineHeight,
        double viewportWidth,
        double viewportHeight)
    {
        if (!IsVisible)
        {
            return;
        }

        const double gap = 8;
        const double edgePadding = 12;

        var width = Bounds.Width > 1 ? Bounds.Width : 420;
        var height = Bounds.Height > 1 ? Bounds.Height : 140;

        var left = Math.Clamp(lineLeftX, edgePadding, Math.Max(edgePadding, viewportWidth - width - edgePadding));

        var belowTop = lineTopY + lineHeight + gap;
        var aboveTop = lineTopY - height - gap;

        // Always keep the exception line itself uncovered: prefer below, flip above if clipped at the bottom.
        double top;
        if (belowTop + height <= viewportHeight - edgePadding || aboveTop < edgePadding)
        {
            top = belowTop;
        }
        else
        {
            top = aboveTop;
        }

        Canvas.SetLeft(this, left);
        Canvas.SetTop(this, top);
    }

    public void Hide()
    {
        IsVisible = false;
        ExceptionLine = null;
        _currentException = null;
        _isObjectExpanded = false;
        _isObjectLoaded = false;
    }

    private async Task ToggleObjectInspectionAsync()
    {
        if (_debugService is null || _currentException is null)
        {
            return;
        }

        _isObjectExpanded = !_isObjectExpanded;
        _objectContainer.IsVisible = _isObjectExpanded;
        _toggleObjectBtn.Content = _isObjectExpanded
            ? "▾ Exception object"
            : "▸ Inspect exception object";

        LayoutUpdatedRequested?.Invoke(this, EventArgs.Empty);

        if (!_isObjectExpanded || _isObjectLoaded)
        {
            return;
        }

        _isObjectLoaded = true;
        if (_currentException.VariablesReference > 0)
        {
            _objectTree.Load(_debugService, _currentException.VariablesReference);
            return;
        }

        var evalName = string.IsNullOrWhiteSpace(_currentException.EvaluateName)
            ? "$exception"
            : _currentException.EvaluateName;

        _objectTree.ShowStatus("Loading exception object...");
        var result = await _debugService.EvaluateAsync(evalName, DebugEvaluateContext.Watch);
        Dispatcher.UIThread.Post(() =>
        {
            if (!_isObjectExpanded || _debugService is null)
            {
                return;
            }

            if (!result.IsError && result.VariablesReference > 0)
            {
                _objectTree.Load(_debugService, result.VariablesReference);
            }
            else if (!result.IsError && !string.IsNullOrWhiteSpace(result.Result))
            {
                _objectTree.ShowStatus(result.Result);
            }
            else
            {
                _objectTree.ShowStatus("Exception object members are not available from the debug adapter.");
            }

            LayoutUpdatedRequested?.Invoke(this, EventArgs.Empty);
        });
    }
}
