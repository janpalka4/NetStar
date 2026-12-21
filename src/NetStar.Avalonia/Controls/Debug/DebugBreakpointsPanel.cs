using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using NetStar.Core.Debug;
using NetStar.Sdk;

namespace NetStar.Avalonia.Controls.Debug;

/// <summary>
/// Manages line breakpoints, function breakpoints, and exception filters.
/// </summary>
public sealed class DebugBreakpointsPanel : UserControl
{
    private readonly StackPanel _contentStack = new() { Spacing = 8, Margin = new Thickness(10, 6) };
    private readonly TextBox _functionInput = new()
    {
        Watermark = "Function breakpoint (Namespace.Type.Method)",
        FontSize = 11.5,
        Height = 26,
        Width = 260,
        VerticalContentAlignment = VerticalAlignment.Center
    };
    private DebugService? _debugService;

    public event EventHandler<(string FilePath, int Line, int Column)>? NavigateRequested;

    public DebugBreakpointsPanel()
    {
        var toolbar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Margin = new Thickness(10, 6),
            VerticalAlignment = VerticalAlignment.Center
        };

        var addFnBtn = new Button
        {
            Content = "+ Function",
            Classes = { "secondary" },
            Height = 26,
            Padding = new Thickness(10, 2),
            FontSize = 11.5,
            VerticalContentAlignment = VerticalAlignment.Center
        };
        addFnBtn.Click += (_, _) =>
        {
            if (_debugService is not null && !string.IsNullOrWhiteSpace(_functionInput.Text))
            {
                _debugService.Breakpoints.AddOrUpdateFunctionBreakpoint(new FunctionBreakpointSpec
                {
                    Name = _functionInput.Text.Trim(),
                    Enabled = true
                });
                _functionInput.Text = string.Empty;
            }
        };

        var clearBtn = new Button
        {
            Content = "Delete All",
            Classes = { "ghost" },
            Height = 26,
            Padding = new Thickness(8, 2),
            FontSize = 11.5,
            VerticalContentAlignment = VerticalAlignment.Center
        };
        clearBtn.Click += (_, _) => _debugService?.Breakpoints.ClearAllBreakpoints();

        toolbar.Children.Add(_functionInput);
        toolbar.Children.Add(addFnBtn);
        toolbar.Children.Add(clearBtn);

        var barBorder = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Child = toolbar };
        barBorder.Bind(Border.BorderBrushProperty, barBorder.GetResourceObservable("Theme.Border"));

        var scroller = new ScrollViewer
        {
            Content = _contentStack,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        Grid.SetRow(barBorder, 0);
        Grid.SetRow(scroller, 1);
        root.Children.Add(barBorder);
        root.Children.Add(scroller);
        Content = root;
    }

    public void Initialize(DebugService debugService)
    {
        if (_debugService is not null)
        {
            _debugService.Breakpoints.FileBreakpointsChanged -= OnFileBreakpointsChanged;
            _debugService.Breakpoints.FunctionBreakpointsChanged -= OnChanged;
            _debugService.Breakpoints.ExceptionFiltersChanged -= OnChanged;
            _debugService.Breakpoints.StatusesChanged -= OnChanged;
        }

        _debugService = debugService;
        _debugService.Breakpoints.FileBreakpointsChanged += OnFileBreakpointsChanged;
        _debugService.Breakpoints.FunctionBreakpointsChanged += OnChanged;
        _debugService.Breakpoints.ExceptionFiltersChanged += OnChanged;
        _debugService.Breakpoints.StatusesChanged += OnChanged;
        Refresh();
    }

    private void OnFileBreakpointsChanged(object? sender, string filePath) => Dispatcher.UIThread.Post(Refresh);
    private void OnChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(Refresh);

    public void Refresh()
    {
        _contentStack.Children.Clear();
        if (_debugService is null)
        {
            return;
        }

        var lineBps = _debugService.Breakpoints.AllBreakpoints;
        var bpList = new StackPanel { Spacing = 0 };
        if (lineBps.Count == 0)
        {
            bpList.Children.Add(new TextBlock
            {
                Text = "No line breakpoints set. Click the editor gutter or press F9.",
                Classes = { "muted" },
                FontSize = 11.5,
                Margin = new Thickness(8, 6)
            });
        }
        else
        {
            for (var i = 0; i < lineBps.Count; i++)
            {
                var bp = lineBps[i];
                var row = new Grid
                {
                    ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto"),
                    Margin = new Thickness(8, 1),
                    Height = 28
                };

                var cb = new CheckBox
                {
                    IsChecked = bp.Enabled,
                    MinHeight = 0,
                    Padding = new Thickness(0),
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 6, 0)
                };
                cb.IsCheckedChanged += (_, _) => _debugService.Breakpoints.SetEnabled(bp.FilePath, bp.Line, cb.IsChecked == true);

                var dot = new Ellipse
                {
                    Width = 9,
                    Height = 9,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 6, 0)
                };
                var dotKey = !bp.Enabled
                    ? "Editor.BreakpointDisabled"
                    : bp.IsConditional
                        ? "Editor.BreakpointConditional"
                        : "Editor.Breakpoint";
                dot.Bind(Shape.FillProperty, dot.GetResourceObservable(dotKey));

                var extra = bp.IsLogpoint ? $"  [log: {bp.LogMessage}]"
                    : bp.IsConditional ? $"  [if: {bp.Condition ?? bp.HitCondition}]"
                    : string.Empty;
                var label = new Button
                {
                    Content = $"{System.IO.Path.GetFileName(bp.FilePath)}:{bp.Line}{extra}",
                    Classes = { "ghost" },
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Center,
                    VerticalContentAlignment = VerticalAlignment.Center,
                    FontSize = 11.5,
                    MinHeight = 0,
                    Height = 22,
                    Padding = new Thickness(4, 0)
                };
                label.Click += (_, _) => NavigateRequested?.Invoke(this, (bp.FilePath, bp.Line, bp.Column ?? 1));

                var deleteBtn = new Button
                {
                    Content = "×",
                    Classes = { "ghost" },
                    FontSize = 12,
                    MinWidth = 0,
                    MinHeight = 0,
                    Width = 20,
                    Height = 20,
                    Padding = new Thickness(0),
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalContentAlignment = HorizontalAlignment.Center,
                    VerticalContentAlignment = VerticalAlignment.Center
                };
                deleteBtn.Click += (_, _) => _debugService.Breakpoints.RemoveBreakpoint(bp.Id);

                Grid.SetColumn(cb, 0);
                Grid.SetColumn(dot, 1);
                Grid.SetColumn(label, 2);
                Grid.SetColumn(deleteBtn, 3);
                row.Children.Add(cb);
                row.Children.Add(dot);
                row.Children.Add(label);
                row.Children.Add(deleteBtn);

                var rowBorder = new Border
                {
                    BorderThickness = i < lineBps.Count - 1 ? new Thickness(0, 0, 0, 1) : new Thickness(0),
                    Child = row
                };
                rowBorder.Bind(Border.BorderBrushProperty, rowBorder.GetResourceObservable("Theme.Border"));
                bpList.Children.Add(rowBorder);
            }
        }

        var bpScroller = new ScrollViewer
        {
            Content = bpList,
            MaxHeight = 160,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        _contentStack.Children.Add(CreateSectionCard($"BREAKPOINTS ({lineBps.Count})", bpScroller));

        var fnBps = _debugService.Breakpoints.AllFunctionBreakpoints;
        if (fnBps.Count > 0)
        {
            var fnList = new StackPanel { Spacing = 0 };
            for (var i = 0; i < fnBps.Count; i++)
            {
                var fn = fnBps[i];
                var row = new Grid
                {
                    ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
                    Margin = new Thickness(8, 1),
                    Height = 28
                };
                var cb = new CheckBox { IsChecked = fn.Enabled, MinHeight = 0, Padding = new Thickness(0), VerticalAlignment = VerticalAlignment.Center };
                cb.IsCheckedChanged += (_, _) => _debugService.Breakpoints.AddOrUpdateFunctionBreakpoint(fn with { Enabled = cb.IsChecked == true });

                var text = new TextBlock { Text = fn.Name, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0) };
                var deleteBtn = new Button
                {
                    Content = "×",
                    Classes = { "ghost" },
                    FontSize = 12,
                    MinWidth = 0,
                    MinHeight = 0,
                    Width = 20,
                    Height = 20,
                    Padding = new Thickness(0),
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalContentAlignment = HorizontalAlignment.Center,
                    VerticalContentAlignment = VerticalAlignment.Center
                };
                deleteBtn.Click += (_, _) => _debugService.Breakpoints.RemoveFunctionBreakpoint(fn.Id);

                Grid.SetColumn(cb, 0);
                Grid.SetColumn(text, 1);
                Grid.SetColumn(deleteBtn, 2);
                row.Children.Add(cb);
                row.Children.Add(text);
                row.Children.Add(deleteBtn);

                var rowBorder = new Border
                {
                    BorderThickness = i < fnBps.Count - 1 ? new Thickness(0, 0, 0, 1) : new Thickness(0),
                    Child = row
                };
                rowBorder.Bind(Border.BorderBrushProperty, rowBorder.GetResourceObservable("Theme.Border"));
                fnList.Children.Add(rowBorder);
            }

            var fnScroller = new ScrollViewer
            {
                Content = fnList,
                MaxHeight = 120,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto
            };
            _contentStack.Children.Add(CreateSectionCard($"FUNCTION BREAKPOINTS ({fnBps.Count})", fnScroller));
        }

        // Exception Settings rendered flat without an enclosing card
        var exHeader = new TextBlock
        {
            Text = "EXCEPTION SETTINGS",
            Classes = { "muted" },
            FontSize = 10.5,
            FontWeight = FontWeight.SemiBold,
            Margin = new Thickness(2, 2, 0, 0)
        };
        _contentStack.Children.Add(exHeader);

        var exStack = new StackPanel { Spacing = 4, Margin = new Thickness(2, 0, 0, 0) };
        var enabledFilters = _debugService.Breakpoints.EnabledExceptionFilters;
        foreach (var (id, label, desc) in new[]
                 {
                     ("user-unhandled", "User-Unhandled Exceptions", "Pause when an exception is not caught in user code."),
                     ("all", "All Thrown Exceptions", "Pause immediately whenever any exception is thrown.")
                 })
        {
            var cb = new CheckBox
            {
                MinHeight = 0,
                IsChecked = enabledFilters.Contains(id, StringComparer.OrdinalIgnoreCase),
                Content = new StackPanel
                {
                    Spacing = 1,
                    Children =
                    {
                        new TextBlock { Text = label, FontSize = 11.5, FontWeight = FontWeight.Medium },
                        new TextBlock { Text = desc, Classes = { "muted" }, FontSize = 10.5 }
                    }
                }
            };
            cb.IsCheckedChanged += (_, _) => _debugService.Breakpoints.SetExceptionFilterEnabled(id, cb.IsChecked == true);
            exStack.Children.Add(cb);
        }

        _contentStack.Children.Add(exStack);
    }

    private static Border CreateSectionCard(string title, Control body)
    {
        var header = new Border
        {
            Padding = new Thickness(8, 3),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = new TextBlock
            {
                Text = title,
                Classes = { "muted" },
                FontSize = 10,
                FontWeight = FontWeight.SemiBold
            }
        };
        header.Bind(Border.BorderBrushProperty, header.GetResourceObservable("Theme.Border"));

        var stack = new StackPanel { Children = { header, body } };
        var card = new Border
        {
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Child = stack
        };
        card.Bind(Border.BackgroundProperty, card.GetResourceObservable("Theme.Card"));
        card.Bind(Border.BorderBrushProperty, card.GetResourceObservable("Theme.Border"));
        return card;
    }
}
