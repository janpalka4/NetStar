using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using NetStar.Avalonia.Controls.Debug;
using NetStar.Core.Debug;
using NetStar.Sdk;

namespace NetStar.Avalonia.Views;

/// <summary>
/// Standalone floating, resizable window for inspecting and editing a debug object's values in memory.
/// </summary>
public sealed class DebugObjectInspectorWindow : Window
{
    private readonly DebugService _debugService;
    private readonly string _expression;
    private readonly DebugObjectTreeView _objectTree = new();
    private readonly TextBlock _valueSummary = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _typeText = new() { Classes = { "muted" }, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _watchButton = new() { Content = "+ Watch", Classes = { "ghost" }, FontSize = 11, Padding = new Thickness(8, 2) };

    public DebugObjectInspectorWindow(
        DebugService debugService,
        string expression,
        DebugEvaluateResult initialResult)
    {
        _debugService = debugService;
        _expression = expression;

        Title = $"Inspect: {expression}";
        Width = 560;
        Height = 380;
        MinWidth = 360;
        MinHeight = 200;
        Topmost = true;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        this.Bind(BackgroundProperty, this.GetResourceObservable("Theme.Popover"));

        var exprLabel = new TextBlock
        {
            Text = expression,
            FontSize = 13,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };

        var refreshBtn = new Button
        {
            Content = "Refresh",
            Classes = { "secondary" },
            Height = 24,
            Padding = new Thickness(8, 1),
            FontSize = 11
        };
        refreshBtn.Click += async (_, _) => await RefreshAsync();

        _watchButton.Content = _debugService.Watches.Expressions.Contains(expression, StringComparer.Ordinal)
            ? "Watched"
            : "+ Watch";
        _watchButton.Click += (_, _) =>
        {
            _debugService.Watches.Add(_expression);
            _watchButton.Content = "Watched";
        };

        var titleGroup = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { exprLabel, _typeText }
        };

        var actionsGroup = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _watchButton, refreshBtn }
        };

        var headerGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        Grid.SetColumn(titleGroup, 0);
        Grid.SetColumn(actionsGroup, 1);
        headerGrid.Children.Add(titleGroup);
        headerGrid.Children.Add(actionsGroup);

        var headerBorder = new Border
        {
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(12, 8),
            Child = new StackPanel
            {
                Spacing = 4,
                Children = { headerGrid, _valueSummary }
            }
        };
        headerBorder.Bind(Border.BackgroundProperty, headerBorder.GetResourceObservable("Theme.Card"));
        headerBorder.Bind(Border.BorderBrushProperty, headerBorder.GetResourceObservable("Theme.Border"));

        var hintText = new TextBlock
        {
            Text = "Double-click any value to edit it in memory (Enter to apply, Esc to cancel).",
            Classes = { "muted" },
            FontSize = 10.5
        };
        var footerBorder = new Border
        {
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(12, 5),
            Child = hintText
        };
        footerBorder.Bind(Border.BorderBrushProperty, footerBorder.GetResourceObservable("Theme.Border"));

        var scroller = new ScrollViewer
        {
            Padding = new Thickness(8, 6),
            Content = _objectTree
        };

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto") };
        Grid.SetRow(headerBorder, 0);
        Grid.SetRow(scroller, 1);
        Grid.SetRow(footerBorder, 2);
        root.Children.Add(headerBorder);
        root.Children.Add(scroller);
        root.Children.Add(footerBorder);
        Content = root;

        ApplyResult(initialResult);
    }

    private void ApplyResult(DebugEvaluateResult result)
    {
        _typeText.Text = string.IsNullOrWhiteSpace(result.Type) ? string.Empty : $"({result.Type})";
        _valueSummary.Text = result.Result;
        _objectTree.Load(_debugService, result.VariablesReference);
    }

    private async Task RefreshAsync()
    {
        if (_debugService.State != DebugSessionState.Paused)
        {
            _valueSummary.Text = "(debugger is not paused)";
            return;
        }

        var result = await _debugService.EvaluateAsync(_expression, DebugEvaluateContext.Watch);
        ApplyResult(result);
    }
}
