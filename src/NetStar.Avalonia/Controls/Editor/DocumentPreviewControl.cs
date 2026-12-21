using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;
using NetStar.Sdk;

namespace NetStar.Avalonia.Controls.Editor;

/// <summary>
/// Theme-aware native preview panel driven by <see cref="IDocumentPreviewProvider"/>
/// (e.g. Markdown preview) using semantic theme resources exclusively.
/// </summary>
public sealed class DocumentPreviewControl : ScrollViewer
{
    protected override Type StyleKeyOverride => typeof(ScrollViewer);

    private readonly StackPanel _contentPanel = new()
    {
        Spacing = 10,
        Margin = new Thickness(24, 20)
    };

    private IThemeService? _themeService;

    public DocumentPreviewControl()
    {
        HorizontalScrollBarVisibility = global::Avalonia.Controls.Primitives.ScrollBarVisibility.Auto;
        VerticalScrollBarVisibility = global::Avalonia.Controls.Primitives.ScrollBarVisibility.Auto;
        AllowAutoHide = false;
        Content = _contentPanel;
        Bind(BackgroundProperty, this.GetResourceObservable("Editor.Background"));
    }

    public void AttachThemeService(IThemeService? themeService)
    {
        if (_themeService is not null)
        {
            _themeService.ThemeChanged -= OnThemeChanged;
        }

        _themeService = themeService;
        if (_themeService is not null)
        {
            _themeService.ThemeChanged += OnThemeChanged;
        }
    }

    private DocumentPreview? _lastPreview;

    private void OnThemeChanged(object? sender, ThemeDefinition e)
    {
        if (_lastPreview is not null)
        {
            Render(_lastPreview);
        }
    }

    public void Clear()
    {
        _lastPreview = null;
        _contentPanel.Children.Clear();
    }

    public void Render(DocumentPreview preview)
    {
        _lastPreview = preview;
        _contentPanel.Children.Clear();

        foreach (var block in preview.Blocks)
        {
            _contentPanel.Children.Add(BuildBlockControl(block));
        }
    }

    private Control BuildBlockControl(PreviewBlock block) => block switch
    {
        PreviewHeading h => BuildHeading(h),
        PreviewParagraph p => BuildInlineTextBlock(p.Inlines, 14, FontWeight.Normal, "Editor.Foreground"),
        PreviewCodeBlock cb => BuildCodeBlock(cb),
        PreviewListItem li => BuildListItem(li),
        PreviewBlockQuote bq => BuildBlockQuote(bq),
        PreviewHorizontalRule => BuildHorizontalRule(),
        PreviewTable t => BuildTable(t),
        _ => new TextBlock()
    };

    private Control BuildHeading(PreviewHeading heading)
    {
        var fontSize = heading.Level switch
        {
            1 => 26,
            2 => 21,
            3 => 17,
            4 => 15,
            _ => 14
        };

        var tb = BuildInlineTextBlock(heading.Inlines, fontSize, FontWeight.SemiBold, "Theme.Foreground");
        tb.Margin = new Thickness(0, heading.Level == 1 ? 4 : 10, 0, 2);

        if (heading.Level <= 2)
        {
            var border = new Border
            {
                Child = tb,
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(0, 0, 0, 4)
            };
            border.Bind(Border.BorderBrushProperty, border.GetResourceObservable("Theme.Border"));
            return border;
        }

        return tb;
    }

    private Control BuildCodeBlock(PreviewCodeBlock codeBlock)
    {
        var stack = new StackPanel { Spacing = 4 };

        if (!string.IsNullOrWhiteSpace(codeBlock.Language))
        {
            var langText = new TextBlock
            {
                Text = codeBlock.Language,
                FontSize = 11,
                FontWeight = FontWeight.Medium
            };
            langText.Bind(TextBlock.ForegroundProperty, langText.GetResourceObservable("Theme.MutedForeground"));
            stack.Children.Add(langText);
        }

        var codeText = new TextBlock
        {
            Text = codeBlock.Code,
            FontFamily = new FontFamily("monospace"),
            FontSize = 13,
            TextWrapping = TextWrapping.NoWrap
        };
        codeText.Bind(TextBlock.ForegroundProperty, codeText.GetResourceObservable("Token.Syntax.String"));
        var codeScroller = new ScrollViewer
        {
            Content = codeText,
            HorizontalScrollBarVisibility = global::Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = global::Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled
        };
        stack.Children.Add(codeScroller);

        var border = new Border
        {
            Child = stack,
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 10)
        };
        border.Bind(Border.BackgroundProperty, border.GetResourceObservable("Theme.Muted"));
        border.Bind(Border.BorderBrushProperty, border.GetResourceObservable("Theme.Border"));
        return border;
    }

    private Control BuildListItem(PreviewListItem item)
    {
        var marker = new TextBlock
        {
            Text = item.Ordered ? $"{item.Index}." : "•",
            FontSize = 14,
            FontWeight = FontWeight.Medium,
            MinWidth = 18
        };
        marker.Bind(TextBlock.ForegroundProperty, marker.GetResourceObservable("Token.Syntax.Number"));

        var content = BuildInlineTextBlock(item.Inlines, 14, FontWeight.Normal, "Editor.Foreground");

        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            Margin = new Thickness(item.IndentLevel * 18, 0, 0, 0)
        };
        Grid.SetColumn(marker, 0);
        Grid.SetColumn(content, 1);
        grid.Children.Add(marker);
        grid.Children.Add(content);
        return grid;
    }

    private Control BuildBlockQuote(PreviewBlockQuote quote)
    {
        var content = BuildInlineTextBlock(quote.Inlines, 14, FontWeight.Normal, "Theme.MutedForeground");
        content.FontStyle = FontStyle.Italic;

        var border = new Border
        {
            Child = content,
            BorderThickness = new Thickness(3, 0, 0, 0),
            Padding = new Thickness(12, 4, 4, 4)
        };
        border.Bind(Border.BorderBrushProperty, border.GetResourceObservable("Theme.Border"));
        border.Bind(Border.BackgroundProperty, border.GetResourceObservable("Theme.Card"));
        return border;
    }

    private static Control BuildHorizontalRule()
    {
        var hr = new Border
        {
            Height = 1,
            Margin = new Thickness(0, 6)
        };
        hr.Bind(Border.BackgroundProperty, hr.GetResourceObservable("Theme.Border"));
        return hr;
    }

    private Control BuildTable(PreviewTable table)
    {
        var grid = new Grid();
        var colCount = Math.Max(table.Headers.Count, table.Rows.Count > 0 ? table.Rows.Max(r => r.Count) : 0);
        for (var c = 0; c < colCount; c++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        }

        grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        for (var c = 0; c < table.Headers.Count; c++)
        {
            var cell = CreateTableCell(table.Headers[c], isHeader: true);
            Grid.SetRow(cell, 0);
            Grid.SetColumn(cell, c);
            grid.Children.Add(cell);
        }

        for (var r = 0; r < table.Rows.Count; r++)
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var row = table.Rows[r];
            for (var c = 0; c < row.Count; c++)
            {
                var cell = CreateTableCell(row[c], isHeader: false);
                Grid.SetRow(cell, r + 1);
                Grid.SetColumn(cell, c);
                grid.Children.Add(cell);
            }
        }

        var border = new Border
        {
            Child = grid,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            HorizontalAlignment = HorizontalAlignment.Left
        };
        border.Bind(Border.BorderBrushProperty, border.GetResourceObservable("Theme.Border"));
        return new ScrollViewer
        {
            Content = border,
            HorizontalScrollBarVisibility = global::Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = global::Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled
        };
    }

    private Control CreateTableCell(IReadOnlyList<PreviewInline> inlines, bool isHeader)
    {
        var tb = BuildInlineTextBlock(
            inlines,
            13,
            isHeader ? FontWeight.SemiBold : FontWeight.Normal,
            isHeader ? "Theme.Foreground" : "Editor.Foreground");

        var cell = new Border
        {
            Child = tb,
            BorderThickness = new Thickness(0, 0, 1, 1),
            Padding = new Thickness(10, 6)
        };
        cell.Bind(Border.BorderBrushProperty, cell.GetResourceObservable("Theme.Border"));
        if (isHeader)
        {
            cell.Bind(Border.BackgroundProperty, cell.GetResourceObservable("Theme.Muted"));
        }

        return cell;
    }

    private TextBlock BuildInlineTextBlock(
        IReadOnlyList<PreviewInline> inlines,
        double fontSize,
        FontWeight defaultWeight,
        string foregroundResource)
    {
        var tb = new TextBlock
        {
            FontSize = fontSize,
            FontWeight = defaultWeight,
            TextWrapping = TextWrapping.Wrap,
            Inlines = new InlineCollection()
        };
        tb.Bind(TextBlock.ForegroundProperty, tb.GetResourceObservable(foregroundResource));

        foreach (var inline in inlines)
        {
            var run = new Run(inline.Text);
            switch (inline.Kind)
            {
                case PreviewInlineKind.Bold:
                    run.FontWeight = FontWeight.Bold;
                    break;
                case PreviewInlineKind.Italic:
                    run.FontStyle = FontStyle.Italic;
                    break;
                case PreviewInlineKind.Code:
                    run.FontFamily = new FontFamily("monospace");
                    BindRunBrush(tb, run, "Token.Syntax.String");
                    break;
                case PreviewInlineKind.Link:
                    run.TextDecorations = TextDecorations.Underline;
                    BindRunBrush(tb, run, "Token.Syntax.Type");
                    break;
            }

            tb.Inlines.Add(run);
        }

        return tb;
    }

    private static void BindRunBrush(Control host, Run run, string resourceKey)
    {
        if (Application.Current?.TryFindResource(resourceKey, out var value) == true && value is IBrush brush)
        {
            run.Foreground = brush;
        }
        else
        {
            run.Bind(TextElement.ForegroundProperty, host.GetResourceObservable(resourceKey));
        }
    }
}
