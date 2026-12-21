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
/// Columnar Watch panel matching the shadcn/Visual Studio DataTip aesthetic:
/// clean toolbar, NAME / VALUE / TYPE columns, semantic vector icons, lazy object expansion,
/// and double-click inline editing in memory.
/// </summary>
public sealed class DebugWatchPanel : UserControl
{
    private readonly TextBox _addInput = new()
    {
        Watermark = "Add watch expression (Enter)...",
        FontSize = 11.5,
        Height = 26,
        VerticalContentAlignment = VerticalAlignment.Center
    };
    private readonly Button _addButton = new()
    {
        Content = "+",
        Classes = { "secondary" },
        Width = 26,
        Height = 26,
        Padding = new Thickness(0),
        HorizontalContentAlignment = HorizontalAlignment.Center,
        VerticalContentAlignment = VerticalAlignment.Center
    };
    private readonly StackPanel _rowsPanel = new() { Spacing = 0 };
    private readonly TextBlock _emptyText = new()
    {
        Text = "No watch expressions. Type an expression above and press Enter.",
        Classes = { "muted" },
        FontSize = 11.5,
        Margin = new Thickness(10, 8)
    };

    private DebugService? _debugService;

    public DebugWatchPanel()
    {
        var inputBar = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            Margin = new Thickness(8, 6)
        };
        _addInput.Margin = new Thickness(0, 0, 6, 0);
        Grid.SetColumn(_addInput, 0);
        Grid.SetColumn(_addButton, 1);
        inputBar.Children.Add(_addInput);
        inputBar.Children.Add(_addButton);

        var barBorder = new Border
        {
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = inputBar
        };
        barBorder.Bind(Border.BorderBrushProperty, barBorder.GetResourceObservable("Theme.Border"));

        // Column headers
        var colHeader = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("220,*,160,28"),
            Margin = new Thickness(8, 3)
        };
        colHeader.Children.Add(MakeColumnHeader("NAME", 0));
        colHeader.Children.Add(MakeColumnHeader("VALUE", 1));
        colHeader.Children.Add(MakeColumnHeader("TYPE", 2));

        var colHeaderBorder = new Border
        {
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = colHeader
        };
        colHeaderBorder.Bind(Border.BackgroundProperty, colHeaderBorder.GetResourceObservable("Theme.Card"));
        colHeaderBorder.Bind(Border.BorderBrushProperty, colHeaderBorder.GetResourceObservable("Theme.Border"));

        _addButton.Click += (_, _) => AddCurrentExpression();
        _addInput.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                AddCurrentExpression();
                e.Handled = true;
            }
        };

        var scroller = new ScrollViewer
        {
            Content = new StackPanel { Children = { _emptyText, _rowsPanel } }
        };

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*") };
        Grid.SetRow(barBorder, 0);
        Grid.SetRow(colHeaderBorder, 1);
        Grid.SetRow(scroller, 2);
        root.Children.Add(barBorder);
        root.Children.Add(colHeaderBorder);
        root.Children.Add(scroller);
        Content = root;
    }

    public void Initialize(DebugService debugService)
    {
        if (_debugService is not null)
        {
            _debugService.Watches.WatchesChanged -= OnWatchesChanged;
            _debugService.ActiveFrameChanged -= OnActiveFrameChanged;
            _debugService.StateChanged -= OnStateChanged;
        }

        _debugService = debugService;
        _debugService.Watches.WatchesChanged += OnWatchesChanged;
        _debugService.ActiveFrameChanged += OnActiveFrameChanged;
        _debugService.StateChanged += OnStateChanged;
        Refresh();
    }

    private void AddCurrentExpression()
    {
        if (_debugService is null || string.IsNullOrWhiteSpace(_addInput.Text))
        {
            return;
        }

        _debugService.Watches.Add(_addInput.Text);
        _addInput.Text = string.Empty;
    }

    private void OnWatchesChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(Refresh);
    private void OnActiveFrameChanged(object? sender, DebugStackFrame? frame) => Dispatcher.UIThread.Post(Refresh);
    private void OnStateChanged(object? sender, DebugSessionState state) => Dispatcher.UIThread.Post(Refresh);

    public async void Refresh()
    {
        _rowsPanel.Children.Clear();
        if (_debugService is null)
        {
            _emptyText.IsVisible = true;
            return;
        }

        var expressions = _debugService.Watches.Expressions;
        _emptyText.IsVisible = expressions.Count == 0;
        var paused = _debugService.State == DebugSessionState.Paused;

        foreach (var expr in expressions)
        {
            string valueText = "(not paused)";
            string? type = null;
            var varsRef = 0;
            var isError = false;

            if (paused)
            {
                var result = await _debugService.EvaluateAsync(expr, DebugEvaluateContext.Watch);
                valueText = result.Result;
                type = result.Type;
                varsRef = result.VariablesReference;
                isError = result.IsError;
            }

            _rowsPanel.Children.Add(CreateWatchRootRow(expr, valueText, type, varsRef, isError));
        }
    }

    private Control CreateWatchRootRow(string expr, string valueText, string? type, int varsRef, bool isError)
    {
        var container = new StackPanel { Spacing = 0 };
        var childrenPanel = new StackPanel { Spacing = 0, IsVisible = false };
        var hasChildren = varsRef > 0;
        var isExpanded = false;
        var isLoaded = false;

        var rowGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("220,*,160,28"),
            MinHeight = 24
        };

        var rowBorder = new Border
        {
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(8, 2),
            Child = rowGrid,
            Background = Brushes.Transparent
        };
        rowBorder.Bind(Border.BorderBrushProperty, rowBorder.GetResourceObservable("Theme.Border"));
        rowBorder.PointerEntered += (_, _) =>
        {
            if (ResolveBrush("Theme.Accent") is IBrush accent) rowBorder.Background = accent;
        };
        rowBorder.PointerExited += (_, _) => rowBorder.Background = Brushes.Transparent;

        var chevronPath = new global::Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse(hasChildren ? "M 4,2.5 L 8.5,6 L 4,9.5 Z" : ""),
            Width = 9,
            Height = 9,
            Stretch = Stretch.Uniform,
            IsVisible = hasChildren,
            Fill = ResolveBrush("Theme.MutedForeground") ?? Brushes.Gray,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        var chevronSlot = new Border { Width = 12, Height = 12, Child = chevronPath, VerticalAlignment = VerticalAlignment.Center };

        var icon = CreateMemberIcon(expr, valueText, type, varsRef);
        var nameText = new TextBlock
        {
            Text = expr,
            FontSize = 11.5,
            FontWeight = FontWeight.Medium,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };

        var leftStack = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { chevronSlot, icon, nameText }
        };

        if (hasChildren)
        {
            leftStack.Cursor = new Cursor(StandardCursorType.Hand);
            leftStack.PointerPressed += (_, e) =>
            {
                e.Handled = true;
                isExpanded = !isExpanded;
                chevronPath.Data = Geometry.Parse(isExpanded ? "M 2,4 L 10,4 L 6,8.5 Z" : "M 4,2.5 L 8.5,6 L 4,9.5 Z");
                childrenPanel.IsVisible = isExpanded;
                if (isExpanded && !isLoaded)
                {
                    isLoaded = true;
                    _ = PopulateChildRowsAsync(childrenPanel, varsRef, depth: 1);
                }
            };
        }

        var valBlock = new TextBlock
        {
            Text = valueText,
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(6, 0)
        };
        if (isError)
        {
            valBlock.Bind(TextBlock.ForegroundProperty, valBlock.GetResourceObservable("Token.Diagnostic.Error"));
        }

        var typeBlock = new TextBlock
        {
            Text = type ?? string.Empty,
            Classes = { "muted" },
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(6, 0)
        };

        var removeBtn = new Button
        {
            Content = "×",
            Classes = { "ghost" },
            FontSize = 12,
            Width = 22,
            Height = 20,
            Padding = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center
        };
        ToolTip.SetTip(removeBtn, "Remove watch");
        removeBtn.Click += (_, _) => _debugService?.Watches.Remove(expr);

        Grid.SetColumn(leftStack, 0);
        Grid.SetColumn(valBlock, 1);
        Grid.SetColumn(typeBlock, 2);
        Grid.SetColumn(removeBtn, 3);
        rowGrid.Children.Add(leftStack);
        rowGrid.Children.Add(valBlock);
        rowGrid.Children.Add(typeBlock);
        rowGrid.Children.Add(removeBtn);

        container.Children.Add(rowBorder);
        container.Children.Add(childrenPanel);
        return container;
    }

    private async Task PopulateChildRowsAsync(StackPanel target, int parentVarsRef, int depth)
    {
        if (_debugService is null)
        {
            return;
        }

        var vars = await _debugService.GetVariablesAsync(parentVarsRef);
        Dispatcher.UIThread.Post(() =>
        {
            target.Children.Clear();
            foreach (var v in vars)
            {
                target.Children.Add(CreateChildRow(v, parentVarsRef, depth));
            }
        });
    }

    private Control CreateChildRow(DebugVariable variable, int parentVarsRef, int depth)
    {
        var current = variable;
        var container = new StackPanel { Spacing = 0 };
        var childrenPanel = new StackPanel { Spacing = 0, IsVisible = false };
        var hasChildren = variable.VariablesReference > 0;
        var isExpanded = false;
        var isLoaded = false;

        var rowGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("220,*,160,28"),
            MinHeight = 22
        };
        var rowBorder = new Border
        {
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(8, 2),
            Child = rowGrid,
            Background = Brushes.Transparent
        };
        rowBorder.Bind(Border.BorderBrushProperty, rowBorder.GetResourceObservable("Theme.Border"));
        rowBorder.PointerEntered += (_, _) =>
        {
            if (ResolveBrush("Theme.Accent") is IBrush accent) rowBorder.Background = accent;
        };
        rowBorder.PointerExited += (_, _) => rowBorder.Background = Brushes.Transparent;

        var chevronPath = new global::Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse(hasChildren ? "M 4,2.5 L 8.5,6 L 4,9.5 Z" : ""),
            Width = 9,
            Height = 9,
            Stretch = Stretch.Uniform,
            IsVisible = hasChildren,
            Fill = ResolveBrush("Theme.MutedForeground") ?? Brushes.Gray,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        var chevronSlot = new Border { Width = 12, Height = 12, Child = chevronPath, VerticalAlignment = VerticalAlignment.Center };

        var leftStack = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Margin = new Thickness(depth * 14, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                chevronSlot,
                CreateMemberIcon(variable.Name, variable.Value, variable.Type, variable.VariablesReference),
                new TextBlock { Text = variable.Name, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis }
            }
        };

        if (hasChildren)
        {
            leftStack.Cursor = new Cursor(StandardCursorType.Hand);
            leftStack.PointerPressed += (_, e) =>
            {
                e.Handled = true;
                isExpanded = !isExpanded;
                chevronPath.Data = Geometry.Parse(isExpanded ? "M 2,4 L 10,4 L 6,8.5 Z" : "M 4,2.5 L 8.5,6 L 4,9.5 Z");
                childrenPanel.IsVisible = isExpanded;
                if (isExpanded && !isLoaded)
                {
                    isLoaded = true;
                    _ = PopulateChildRowsAsync(childrenPanel, current.VariablesReference, depth + 1);
                }
            };
        }

        var valHost = new ContentControl { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0) };
        var valText = new TextBlock
        {
            Text = variable.Value,
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Cursor = new Cursor(StandardCursorType.Ibeam)
        };
        valHost.Content = valText;
        valText.DoubleTapped += (_, e) =>
        {
            e.Handled = true;
            BeginEdit(valHost, valText, parentVarsRef, current, updated =>
            {
                current = updated;
                valText.Text = updated.Value;
            });
        };

        var typeText = new TextBlock
        {
            Text = variable.Type ?? string.Empty,
            Classes = { "muted" },
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(6, 0)
        };

        Grid.SetColumn(leftStack, 0);
        Grid.SetColumn(valHost, 1);
        Grid.SetColumn(typeText, 2);
        rowGrid.Children.Add(leftStack);
        rowGrid.Children.Add(valHost);
        rowGrid.Children.Add(typeText);

        container.Children.Add(rowBorder);
        container.Children.Add(childrenPanel);
        return container;
    }

    private void BeginEdit(ContentControl host, TextBlock display, int parentVarsRef, DebugVariable variable, Action<DebugVariable> onUpdated)
    {
        if (_debugService is null) return;
        var box = new TextBox { Text = variable.Value, FontSize = 11.5, Height = 22, MinHeight = 22, Padding = new Thickness(4, 1) };
        var done = false;
        void Restore() { if (!done) { done = true; host.Content = display; } }

        box.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Escape) { e.Handled = true; Restore(); }
            else if (e.Key == Key.Enter)
            {
                e.Handled = true;
                var updated = await _debugService.SetVariableAsync(parentVarsRef, variable.Name, box.Text ?? string.Empty);
                Dispatcher.UIThread.Post(() => { if (updated is not null) onUpdated(updated); Restore(); });
            }
        };
        box.LostFocus += (_, _) => Restore();
        host.Content = box;
        Dispatcher.UIThread.Post(() => { box.Focus(); box.SelectAll(); });
    }

    private static TextBlock MakeColumnHeader(string title, int col)
    {
        var tb = new TextBlock
        {
            Text = title,
            Classes = { "muted" },
            FontSize = 10,
            FontWeight = FontWeight.SemiBold,
            Margin = new Thickness(col == 0 ? 0 : 6, 0)
        };
        Grid.SetColumn(tb, col);
        return tb;
    }

    private static Control CreateMemberIcon(string name, string value, string? type, int varsRef)
    {
        var t = type ?? string.Empty;
        var isSpecial = name.Contains("Non-Public", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Static", StringComparison.OrdinalIgnoreCase);
        var isCollection = value.Contains('[') || t.Contains("[]") || t.Contains("List", StringComparison.Ordinal) || t.Contains("Dictionary", StringComparison.Ordinal);
        var isField = !isSpecial && (name.StartsWith('_') || name.StartsWith("m_", StringComparison.Ordinal));

        var (path, token) = isSpecial
            ? ("M 8,2 L 13.5,5 V 11 L 8,14 L 2.5,11 V 5 Z M 2.5,5 L 8,8 L 13.5,5 M 8,8 V 14", "Token.Syntax.Type")
            : isCollection && varsRef > 0
                ? ("M 5.5,2.5 H 3 V 13.5 H 5.5 M 10.5,2.5 H 13 V 13.5 H 10.5 M 6.5,6 H 9.5 M 6.5,10 H 9.5", "Token.Syntax.Number")
                : varsRef > 0 && !isField
                    ? ("M 8,2 L 13.5,5 V 11 L 8,14 L 2.5,11 V 5 Z M 2.5,5 L 8,8 L 13.5,5 M 8,8 V 14", "Token.Syntax.Method")
                    : isField
                        ? ("M 2.5,6.2 L 8,3.2 L 13.5,6.2 L 8,9.2 Z M 2.5,6.2 V 10.3 L 8,13.2 L 13.5,10.3 V 6.2 M 8,9.2 V 13.2", "Token.Syntax.Property")
                        : ("M 11.4,3.1 A 2.6,2.6 0 0 0 8.2,6.4 L 3.1,11.5 A 1.1,1.1 0 0 0 4.6,13 L 9.7,7.9 A 2.6,2.6 0 0 0 13,4.7 L 11.1,6.6 L 9.5,5 Z", "Theme.MutedForeground");

        var brush = ResolveBrush(token) ?? ResolveBrush("Theme.MutedForeground") ?? Brushes.Gray;
        return new Viewbox
        {
            Width = 13,
            Height = 13,
            VerticalAlignment = VerticalAlignment.Center,
            Child = new global::Avalonia.Controls.Shapes.Path
            {
                Data = Geometry.Parse(path),
                Width = 16,
                Height = 16,
                Stroke = brush,
                StrokeThickness = 1.3,
                StrokeLineCap = PenLineCap.Round,
                StrokeJoin = PenLineJoin.Round,
                Fill = Brushes.Transparent
            }
        };
    }

    private static IBrush? ResolveBrush(string key) =>
        Application.Current?.TryFindResource(key, out var value) == true && value is IBrush brush
            ? brush
            : null;
}
