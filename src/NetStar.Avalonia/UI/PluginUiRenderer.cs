using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using NetStar.Sdk;

namespace NetStar.Avalonia.UI;

/// <summary>
/// Renders declarative, framework-agnostic <see cref="UiElement"/> trees from plugins
/// into shadcn-styled Avalonia controls bound exclusively to semantic theme resources.
/// Tracks keyed controls so plugins can update text, enabled state, or list children in place
/// without rebuilding the tree or losing keyboard focus.
/// </summary>
public sealed class PluginUiHostPanel : UserControl
{
    private readonly Dictionary<string, Control> _keyedControls = new(StringComparer.Ordinal);
    private readonly Dictionary<string, TextBlock> _keyedBadgeTexts = new(StringComparer.Ordinal);

    public void Render(UiElement root)
    {
        ArgumentNullException.ThrowIfNull(root);
        _keyedControls.Clear();
        _keyedBadgeTexts.Clear();
        Content = BuildControl(root);
    }

    public void SetText(string key, string value, UiColorToken? color = null)
    {
        if (_keyedBadgeTexts.TryGetValue(key, out var badgeText))
        {
            badgeText.Text = value;
            if (color.HasValue)
            {
                ApplyForeground(badgeText, color.Value);
            }

            return;
        }

        if (!_keyedControls.TryGetValue(key, out var control))
        {
            return;
        }

        switch (control)
        {
            case TextBlock tb:
                tb.Text = value;
                if (color.HasValue)
                {
                    ApplyForeground(tb, color.Value);
                }

                break;

            case TextBox box:
                if (!string.Equals(box.Text, value, StringComparison.Ordinal))
                {
                    box.Text = value;
                }

                break;

            case Button btn:
                btn.Content = value;
                break;
        }
    }

    public void SetEnabled(string key, bool isEnabled)
    {
        if (_keyedControls.TryGetValue(key, out var control))
        {
            control.IsEnabled = isEnabled;
        }
    }

    public void ReplaceChildren(string key, IReadOnlyList<UiElement> children)
    {
        if (!_keyedControls.TryGetValue(key, out var control) || control is not StackPanel stack)
        {
            return;
        }

        // Remove stale keyed entries from previous children before rebuilding them.
        foreach (var oldChild in stack.Children)
        {
            RemoveKeyedSubtree(oldChild);
        }

        stack.Children.Clear();
        foreach (var child in children)
        {
            stack.Children.Add(BuildControl(child));
        }
    }

    public void UpdateSparkline(string key, IReadOnlyList<double> values, double? maxValue = null)
    {
        if (_keyedControls.TryGetValue(key, out var control) && control is SparklineControl sparkline)
        {
            sparkline.UpdateValues(values, maxValue);
        }
    }

    private void RemoveKeyedSubtree(Control control)
    {
        var keysToRemove = _keyedControls
            .Where(kvp => ReferenceEquals(kvp.Value, control))
            .Select(kvp => kvp.Key)
            .ToList();
        foreach (var key in keysToRemove)
        {
            _keyedControls.Remove(key);
            _keyedBadgeTexts.Remove(key);
        }

        if (control is Panel panel)
        {
            foreach (var child in panel.Children)
            {
                RemoveKeyedSubtree(child);
            }
        }
        else if (control is Decorator decorator && decorator.Child is Control decChild)
        {
            RemoveKeyedSubtree(decChild);
        }
        else if (control is ContentControl cc && cc.Content is Control contentChild)
        {
            RemoveKeyedSubtree(contentChild);
        }
    }

    private Control BuildControl(UiElement element)
    {
        Control control = element switch
        {
            UiText text => BuildText(text),
            UiBadge badge => BuildBadge(badge),
            UiButton button => BuildButton(button),
            UiTextInput input => BuildTextInput(input),
            UiStack stack => BuildStack(stack),
            UiGrid grid => BuildGrid(grid),
            UiBorder border => BuildBorder(border),
            UiScrollView scroll => BuildScrollView(scroll),
            UiSeparator sep => BuildSeparator(sep),
            UiEmptyState empty => BuildEmptyState(empty),
            UiSparkline sparkline => BuildSparkline(sparkline),
            _ => new TextBlock { Text = element.GetType().Name, FontSize = 11.5 }
        };

        if (!string.IsNullOrWhiteSpace(element.Key))
        {
            _keyedControls[element.Key] = control;
        }

        return control;
    }

    private static TextBlock BuildText(UiText t)
    {
        var tb = new TextBlock
        {
            Text = t.Text,
            FontSize = t.FontSize,
            FontWeight = t.Bold ? FontWeight.SemiBold : FontWeight.Normal,
            VerticalAlignment = MapAlignment(t.VerticalAlignment)
        };

        if (t.Width.HasValue)
        {
            tb.Width = t.Width.Value;
        }

        if (t.TrimEllipsis)
        {
            tb.TextTrimming = TextTrimming.CharacterEllipsis;
        }

        if (t.Wrap)
        {
            tb.TextWrapping = TextWrapping.Wrap;
        }

        if (t.Margin.HasValue)
        {
            tb.Margin = ToThickness(t.Margin.Value);
        }

        if (t.Color != UiColorToken.Default)
        {
            ApplyForeground(tb, t.Color);
        }
        else if (t.Muted)
        {
            tb.Classes.Add("muted");
        }

        return tb;
    }

    private Control BuildBadge(UiBadge b)
    {
        var tb = new TextBlock
        {
            Text = b.Text,
            FontSize = b.FontSize,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };

        if (b.Width.HasValue)
        {
            tb.Width = b.Width.Value;
        }

        ApplyForeground(tb, b.Color);

        if (!string.IsNullOrWhiteSpace(b.Key))
        {
            _keyedBadgeTexts[b.Key] = tb;
        }

        return tb;
    }

    private static Button BuildButton(UiButton b)
    {
        var styleClass = b.Variant switch
        {
            UiButtonVariant.Primary => "primary",
            UiButtonVariant.Secondary => "secondary",
            UiButtonVariant.Ghost => "ghost",
            UiButtonVariant.Destructive => "destructive",
            _ => "secondary"
        };

        var btn = new Button
        {
            Content = b.TrimEllipsis
                ? new TextBlock
                {
                    Text = b.Label,
                    FontSize = b.FontSize,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center
                }
                : b.Label,
            FontSize = b.FontSize,
            IsEnabled = b.IsEnabled,
            MinHeight = 26,
            Padding = b.Padding.HasValue ? ToThickness(b.Padding.Value) : new Thickness(10, 4),
            VerticalContentAlignment = VerticalAlignment.Center,
            HorizontalContentAlignment = MapHorizontalAlignment(b.HorizontalContentAlignment),
            HorizontalAlignment = b.HorizontalContentAlignment == UiAlignment.Start ? HorizontalAlignment.Stretch : HorizontalAlignment.Left
        };
        btn.Classes.Add(styleClass);

        if (b.Margin.HasValue)
        {
            btn.Margin = ToThickness(b.Margin.Value);
        }

        if (!string.IsNullOrWhiteSpace(b.Tooltip))
        {
            ToolTip.SetTip(btn, b.Tooltip);
        }

        btn.Click += async (_, _) => await b.OnClick();
        return btn;
    }

    private static TextBox BuildTextInput(UiTextInput input)
    {
        var box = new TextBox
        {
            Text = input.Text,
            Watermark = input.Placeholder,
            IsReadOnly = input.IsReadOnly
        };
        box.Classes.Add("shadcn");

        if (input.Margin.HasValue)
        {
            box.Margin = ToThickness(input.Margin.Value);
        }

        if (input.OnTextChanged is not null)
        {
            box.TextChanged += (_, _) => input.OnTextChanged(box.Text ?? string.Empty);
        }

        if (input.OnSubmit is not null)
        {
            box.KeyDown += async (_, e) =>
            {
                if (e.Key == Key.Enter)
                {
                    e.Handled = true;
                    await input.OnSubmit(box.Text ?? string.Empty);
                }
            };
        }

        return box;
    }

    private StackPanel BuildStack(UiStack s)
    {
        var panel = new StackPanel
        {
            Orientation = s.Orientation == UiOrientation.Horizontal ? Orientation.Horizontal : Orientation.Vertical,
            Spacing = s.Spacing,
            HorizontalAlignment = MapHorizontalAlignment(s.HorizontalAlignment),
            VerticalAlignment = MapAlignment(s.VerticalAlignment)
        };

        if (s.Margin.HasValue)
        {
            panel.Margin = ToThickness(s.Margin.Value);
        }

        foreach (var child in s.Children)
        {
            panel.Children.Add(BuildControl(child));
        }

        return panel;
    }

    private Grid BuildGrid(UiGrid g)
    {
        var grid = new Grid();
        if (g.Columns.Count > 0)
        {
            grid.ColumnDefinitions = ColumnDefinitions.Parse(string.Join(',', g.Columns));
        }

        if (g.Rows.Count > 0)
        {
            grid.RowDefinitions = RowDefinitions.Parse(string.Join(',', g.Rows));
        }

        if (g.Margin.HasValue)
        {
            grid.Margin = ToThickness(g.Margin.Value);
        }

        foreach (var child in g.Children)
        {
            var ctrl = BuildControl(child.Element);
            Grid.SetColumn(ctrl, child.Column);
            Grid.SetRow(ctrl, child.Row);
            if (child.ColumnSpan > 1)
            {
                Grid.SetColumnSpan(ctrl, child.ColumnSpan);
            }

            if (child.RowSpan > 1)
            {
                Grid.SetRowSpan(ctrl, child.RowSpan);
            }

            grid.Children.Add(ctrl);
        }

        return grid;
    }

    private Border BuildBorder(UiBorder b)
    {
        var border = new Border
        {
            Padding = b.Padding.HasValue ? ToThickness(b.Padding.Value) : new Thickness(0),
            BorderThickness = b.BorderThickness.HasValue ? ToThickness(b.BorderThickness.Value) : new Thickness(0),
            CornerRadius = new CornerRadius(b.CornerRadius),
            Child = b.Child is not null ? BuildControl(b.Child) : null
        };

        if (b.Margin.HasValue)
        {
            border.Margin = ToThickness(b.Margin.Value);
        }

        if (b.BorderThickness.HasValue)
        {
            border.Bind(Border.BorderBrushProperty, border.GetResourceObservable("Theme.Border"));
        }

        if (b.UseCardBackground)
        {
            border.Bind(Border.BackgroundProperty, border.GetResourceObservable("Theme.Card"));
        }

        return border;
    }

    private ScrollViewer BuildScrollView(UiScrollView s) =>
        new()
        {
            Padding = s.Padding.HasValue ? ToThickness(s.Padding.Value) : new Thickness(0),
            HorizontalScrollBarVisibility = s.HorizontalScroll ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = BuildControl(s.Content)
        };

    private static Border BuildSeparator(UiSeparator s)
    {
        var sep = s.Vertical
            ? new Border { Width = 1, Margin = new Thickness(4, 0) }
            : new Border { Height = 1, Margin = new Thickness(0, 4) };
        sep.Bind(Border.BackgroundProperty, sep.GetResourceObservable("Theme.Border"));
        return sep;
    }

    private static TextBlock BuildEmptyState(UiEmptyState e)
    {
        var tb = new TextBlock
        {
            Text = e.Message,
            FontSize = 12,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12)
        };
        tb.Classes.Add("muted");
        return tb;
    }

    private static void ApplyForeground(TextBlock tb, UiColorToken token)
    {
        tb.Bind(TextBlock.ForegroundProperty, tb.GetResourceObservable(GetTokenResourceKey(token)));
    }

    private static string GetTokenResourceKey(UiColorToken token) => token switch
    {
        UiColorToken.Muted => "Theme.MutedForeground",
        UiColorToken.Primary => "Theme.Primary",
        UiColorToken.Destructive => "Theme.Destructive",
        UiColorToken.SyntaxKeyword => "Token.Syntax.Keyword",
        UiColorToken.SyntaxType => "Token.Syntax.Type",
        UiColorToken.SyntaxMethod => "Token.Syntax.Method",
        UiColorToken.SyntaxString => "Token.Syntax.String",
        UiColorToken.SyntaxNumber => "Token.Syntax.Number",
        UiColorToken.SyntaxComment => "Token.Syntax.Comment",
        UiColorToken.DiagnosticError => "Token.Diagnostic.Error",
        UiColorToken.DiagnosticWarning => "Token.Diagnostic.Warning",
        UiColorToken.DiagnosticInfo => "Token.Diagnostic.Info",
        _ => "Theme.Foreground"
    };

    private static Control BuildSparkline(UiSparkline s)
    {
        var ctrl = new SparklineControl(s);
        if (s.Margin.HasValue)
        {
            ctrl.Margin = ToThickness(s.Margin.Value);
        }

        return ctrl;
    }

    private sealed class SparklineControl : Control
    {
        private readonly string _accentKey;
        private readonly bool _showAreaFill;
        private readonly bool _showLatestDot;
        private readonly double? _fixedMin;
        private double? _fixedMax;
        private IReadOnlyList<double> _values;

        public SparklineControl(UiSparkline spec)
        {
            _accentKey = GetTokenResourceKey(spec.Color);
            _showAreaFill = spec.ShowAreaFill;
            _showLatestDot = spec.ShowLatestDot;
            _fixedMin = spec.MinValue;
            _fixedMax = spec.MaxValue;
            _values = spec.Values;
            Height = spec.Height;
            ClipToBounds = true;
        }

        public void UpdateValues(IReadOnlyList<double> values, double? maxValue)
        {
            _values = values;
            if (maxValue.HasValue)
            {
                _fixedMax = maxValue;
            }

            InvalidateVisual();
        }

        public override void Render(DrawingContext context)
        {
            base.Render(context);
            var w = Bounds.Width;
            var h = Bounds.Height;
            if (w < 6 || h < 6)
            {
                return;
            }

            var accentColor = ResolveColor(_accentKey, Colors.CornflowerBlue);
            var guideColor = ResolveColor("Theme.Border", Colors.Gray);

            // Subtle horizontal guide lines (top, mid, baseline)
            var guidePen = new Pen(new SolidColorBrush(Color.FromArgb(90, guideColor.R, guideColor.G, guideColor.B)), 1);
            context.DrawLine(guidePen, new Point(0, h - 1), new Point(w, h - 1));
            context.DrawLine(guidePen, new Point(0, h * 0.5), new Point(w, h * 0.5));

            if (_values.Count == 0)
            {
                return;
            }

            var min = _fixedMin ?? _values.Min();
            var max = _fixedMax ?? _values.Max();
            var range = max - min;
            if (range < 0.0001)
            {
                range = max > 0 ? max : 1.0;
                min = Math.Max(0, min - range * 0.25);
                max = min + range * 1.25;
                range = max - min;
            }

            const double padTop = 5;
            const double padBottom = 3;
            var plotH = Math.Max(1, h - padTop - padBottom);

            var points = new Point[_values.Count];
            if (_values.Count == 1)
            {
                var y = padTop + plotH * (1.0 - Math.Clamp((_values[0] - min) / range, 0, 1));
                points[0] = new Point(w, y);
            }
            else
            {
                var stepX = w / (_values.Count - 1);
                for (var i = 0; i < _values.Count; i++)
                {
                    var norm = Math.Clamp((_values[i] - min) / range, 0, 1);
                    points[i] = new Point(i * stepX, padTop + plotH * (1.0 - norm));
                }
            }

            if (points.Length >= 2)
            {
                if (_showAreaFill)
                {
                    var areaGeo = new StreamGeometry();
                    using (var ctx = areaGeo.Open())
                    {
                        ctx.BeginFigure(new Point(points[0].X, h - 1), isFilled: true);
                        for (var i = 0; i < points.Length; i++)
                        {
                            ctx.LineTo(points[i]);
                        }

                        ctx.LineTo(new Point(points[^1].X, h - 1));
                        ctx.EndFigure(isClosed: true);
                    }

                    var areaBrush = new LinearGradientBrush
                    {
                        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                        EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
                        GradientStops =
                        {
                            new GradientStop(Color.FromArgb(85, accentColor.R, accentColor.G, accentColor.B), 0),
                            new GradientStop(Color.FromArgb(6, accentColor.R, accentColor.G, accentColor.B), 1)
                        }
                    };
                    context.DrawGeometry(areaBrush, null, areaGeo);
                }

                var lineGeo = new StreamGeometry();
                using (var ctx = lineGeo.Open())
                {
                    ctx.BeginFigure(points[0], isFilled: false);
                    for (var i = 1; i < points.Length; i++)
                    {
                        ctx.LineTo(points[i]);
                    }

                    ctx.EndFigure(isClosed: false);
                }

                var linePen = new Pen(
                    new SolidColorBrush(accentColor),
                    thickness: 1.8,
                    lineCap: PenLineCap.Round,
                    lineJoin: PenLineJoin.Round);
                context.DrawGeometry(null, linePen, lineGeo);
            }

            if (_showLatestDot && points.Length >= 1)
            {
                var last = points[^1];
                var dotX = Math.Clamp(last.X, 4, w - 4);
                var dotY = Math.Clamp(last.Y, 4, h - 4);
                var center = new Point(dotX, dotY);
                context.DrawEllipse(
                    new SolidColorBrush(Color.FromArgb(65, accentColor.R, accentColor.G, accentColor.B)),
                    null,
                    center,
                    5.5,
                    5.5);
                context.DrawEllipse(
                    new SolidColorBrush(accentColor),
                    null,
                    center,
                    2.6,
                    2.6);
            }
        }

        private Color ResolveColor(string resourceKey, Color fallback)
        {
            if (this.TryFindResource(resourceKey, ActualThemeVariant, out var res))
            {
                if (res is ISolidColorBrush brush)
                {
                    return brush.Color;
                }

                if (res is Color color)
                {
                    return color;
                }
            }

            return fallback;
        }
    }

    private static Thickness ToThickness(UiThickness t) => new(t.Left, t.Top, t.Right, t.Bottom);

    private static VerticalAlignment MapAlignment(UiAlignment alignment) => alignment switch
    {
        UiAlignment.Start => VerticalAlignment.Top,
        UiAlignment.Center => VerticalAlignment.Center,
        UiAlignment.End => VerticalAlignment.Bottom,
        UiAlignment.Stretch => VerticalAlignment.Stretch,
        _ => VerticalAlignment.Center
    };

    private static HorizontalAlignment MapHorizontalAlignment(UiAlignment alignment) => alignment switch
    {
        UiAlignment.Start => HorizontalAlignment.Left,
        UiAlignment.Center => HorizontalAlignment.Center,
        UiAlignment.End => HorizontalAlignment.Right,
        UiAlignment.Stretch => HorizontalAlignment.Stretch,
        _ => HorizontalAlignment.Stretch
    };
}
