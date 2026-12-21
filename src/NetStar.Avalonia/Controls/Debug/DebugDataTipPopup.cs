using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using NetStar.Avalonia.Views;
using NetStar.Core.Debug;
using NetStar.Sdk;

namespace NetStar.Avalonia.Controls.Debug;

/// <summary>
/// Visual Studio-style interactive DataTip popup shown when hovering over a variable while paused.
/// Features compact two-column member inspection, inline memory editing (double-click a value),
/// pinning to Watch, and popping out into a floating <see cref="DebugObjectInspectorWindow"/>.
/// </summary>
public sealed class DebugDataTipPopup
{
    private readonly Control _placementTarget;
    private readonly Popup _popup;
    private readonly Border _card;
    private readonly Border _headerBorder;
    private readonly global::Avalonia.Controls.Shapes.Path _headerIcon;
    private readonly global::Avalonia.Controls.Shapes.Path _popOutIcon;
    private readonly TextBlock _exprText = new() { FontSize = 12, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _typeText = new() { Classes = { "muted" }, FontSize = 11, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _valueText = new() { FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 2, 4, 4) };
    private readonly DebugObjectTreeView _objectTree = new() { MaxHeight = 280 };
    private readonly Button _watchButton = new() { Content = "+ Watch", Classes = { "ghost" }, FontSize = 10.5, Padding = new Thickness(6, 1) };
    private readonly Button _closeBtn = new() { Content = "×", Classes = { "ghost" }, FontSize = 13, Padding = new Thickness(5, 0) };
    private readonly DispatcherTimer _closeTimer;

    private DebugService? _debugService;
    private string? _currentExpression;
    private DebugEvaluateResult? _currentResult;
    private bool _isPointerOverPopup;

    public bool IsOpen => _popup.IsOpen;
    public bool IsPointerOver => _isPointerOverPopup || _card.IsPointerOver;
    public string? CurrentExpression => _currentExpression;

    public DebugDataTipPopup(Control placementTarget)
    {
        _placementTarget = placementTarget;

        _popOutIcon = new global::Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse("M2 2 H7 V3.5 H3.5 V10.5 H10.5 V7 H12 V12 H2 Z M7.5 2 H12 V6.5 H10.5 V4.5 L6.5 8.5 L5.5 7.5 L9.5 3.5 H7.5 Z"),
            Width = 11,
            Height = 11,
            Stretch = Stretch.Uniform
        };
        var popOutBtn = new Button
        {
            Classes = { "ghost" },
            Padding = new Thickness(5, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Content = _popOutIcon
        };
        ToolTip.SetTip(popOutBtn, "Open in floating window");
        popOutBtn.Click += (_, _) => PopOutToWindow();

        _closeBtn.Click += (_, _) => Hide();

        _watchButton.Click += (_, _) =>
        {
            if (_debugService is not null && !string.IsNullOrWhiteSpace(_currentExpression))
            {
                _debugService.Watches.Add(_currentExpression);
                _watchButton.Content = "Watched";
            }
        };

        // Compact header icon (wrench-like indicator matching Visual Studio DataTip)
        _headerIcon = new global::Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse("M 8,2 L 13.5,5 V 11 L 8,14 L 2.5,11 V 5 Z M 2.5,5 L 8,8 L 13.5,5 M 8,8 V 14"),
            Width = 13,
            Height = 13,
            Stretch = Stretch.Uniform,
            StrokeThickness = 1.3,
            StrokeLineCap = PenLineCap.Round,
            StrokeJoin = PenLineJoin.Round,
            Fill = Brushes.Transparent,
            Margin = new Thickness(0, 0, 5, 0),
            VerticalAlignment = VerticalAlignment.Center
        };

        var titleStack = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _headerIcon, _exprText, _typeText }
        };

        var actionStack = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _watchButton, popOutBtn, _closeBtn }
        };

        var header = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto")
        };
        Grid.SetColumn(titleStack, 0);
        Grid.SetColumn(actionStack, 1);
        header.Children.Add(titleStack);
        header.Children.Add(actionStack);

        _headerBorder = new Border
        {
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(8, 5),
            Child = header
        };

        var bodyStack = new StackPanel
        {
            Spacing = 0,
            Children =
            {
                _valueText,
                _objectTree
            }
        };

        var scroller = new ScrollViewer
        {
            Content = bodyStack,
            MaxHeight = 320,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        var cardGrid = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        Grid.SetRow(_headerBorder, 0);
        Grid.SetRow(scroller, 1);
        cardGrid.Children.Add(_headerBorder);
        cardGrid.Children.Add(scroller);

        _card = new Border
        {
            MinWidth = 420,
            MaxWidth = 640,
            MaxHeight = 420,
            CornerRadius = new CornerRadius(0),
            BorderThickness = new Thickness(1),
            Child = cardGrid
        };

        _card.PointerEntered += (_, _) =>
        {
            _isPointerOverPopup = true;
            _closeTimer?.Stop();
        };
        _card.PointerExited += (_, _) =>
        {
            _isPointerOverPopup = false;
            ScheduleHide();
        };

        _popup = new Popup
        {
            PlacementTarget = placementTarget,
            Placement = PlacementMode.AnchorAndGravity,
            IsLightDismissEnabled = false,
            Child = _card
        };

        ApplyTheme();
        _popup.Closed += (_, _) =>
        {
            _isPointerOverPopup = false;
            _currentExpression = null;
            _currentResult = null;
        };

        _closeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(650) };
        _closeTimer.Tick += (_, _) =>
        {
            _closeTimer.Stop();
            if (!_isPointerOverPopup && !_card.IsPointerOver && !_objectTree.IsEditing)
            {
                Hide();
            }
        };
    }

    public void Show(
        DebugService debugService,
        string expression,
        DebugEvaluateResult result,
        Point positionInEditor)
    {
        _debugService = debugService;
        _currentExpression = expression;
        _currentResult = result;
        _closeTimer.Stop();

        _exprText.Text = expression;
        _typeText.Text = string.IsNullOrWhiteSpace(result.Type) ? string.Empty : $"({result.Type})";
        _valueText.Text = result.Result;
        _watchButton.Content = debugService.Watches.Expressions.Contains(expression, StringComparer.Ordinal)
            ? "Watched"
            : "+ Watch";

        ApplyTheme();

        if (result.VariablesReference > 0)
        {
            _valueText.IsVisible = false;
            _objectTree.IsVisible = true;
            _objectTree.Load(debugService, result.VariablesReference);
        }
        else
        {
            _valueText.IsVisible = true;
            _objectTree.IsVisible = false;
        }

        _popup.Placement = PlacementMode.AnchorAndGravity;
        _popup.PlacementRect = new Rect(positionInEditor.X, positionInEditor.Y, 1, 1);
        _popup.HorizontalOffset = 4;
        _popup.VerticalOffset = 14;
        _popup.IsOpen = true;
    }

    public void PopOutToWindow()
    {
        if (_debugService is null || string.IsNullOrWhiteSpace(_currentExpression) || _currentResult is null)
        {
            return;
        }

        var expr = _currentExpression;
        var result = _currentResult;
        var debugService = _debugService;
        Hide();

        var win = new DebugObjectInspectorWindow(debugService, expr, result);
        var owner = TopLevel.GetTopLevel(_placementTarget) as Window;
        if (owner is not null)
        {
            win.Show(owner);
        }
        else
        {
            win.Show();
        }
    }

    public void ScheduleHide()
    {
        if (!_popup.IsOpen || _isPointerOverPopup || _card.IsPointerOver || _objectTree.IsEditing)
        {
            return;
        }

        _closeTimer.Stop();
        _closeTimer.Start();
    }

    public void Hide()
    {
        _closeTimer.Stop();
        _popup.IsOpen = false;
        _currentExpression = null;
        _currentResult = null;
    }

    private void ApplyTheme()
    {
        var popover = ResolveBrush("Theme.Popover");
        var popoverFg = ResolveBrush("Theme.PopoverForeground");
        var card = ResolveBrush("Theme.Card");
        var border = ResolveBrush("Theme.Border");
        var muted = ResolveBrush("Theme.MutedForeground");

        if (popover is not null) _card.Background = popover;
        if (border is not null)
        {
            _card.BorderBrush = border;
            _headerBorder.BorderBrush = border;
        }
        if (card is not null) _headerBorder.Background = card;
        if (popoverFg is not null)
        {
            _exprText.Foreground = popoverFg;
            _valueText.Foreground = popoverFg;
        }
        if (muted is not null)
        {
            _typeText.Foreground = muted;
            _headerIcon.Stroke = ResolveBrush("Token.Syntax.Type") ?? muted;
            _popOutIcon.Fill = muted;
            _watchButton.Foreground = muted;
            _closeBtn.Foreground = muted;
        }
    }

    private static IBrush? ResolveBrush(string key) =>
        Application.Current?.TryFindResource(key, out var value) == true && value is IBrush brush
            ? brush
            : null;
}
