using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using NetStar.Avalonia.Localization;
using NetStar.Sdk;

namespace NetStar.Avalonia.Controls;

/// <summary>
/// Dockable panel displaying live diagnostics (errors, warnings, info) collected from the editor.
/// </summary>
public sealed class ErrorListPanel : UserControl
{
    private sealed record ErrorListEntry(
        string DocumentKey,
        string? FilePath,
        string FileName,
        int Line,
        int Column,
        DiagnosticSeverity Severity,
        string? Code,
        string Message);

    private readonly Dictionary<string, List<ErrorListEntry>> _entriesByDocument = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<ErrorListEntry> _solutionEntries = [];

    public void SetSolutionDiagnostics(IReadOnlyList<SolutionDiagnosticItem>? diagnostics)
    {
        Dispatcher.UIThread.Post(() =>
        {
            _solutionEntries.Clear();
            if (diagnostics is not null)
            {
                foreach (var d in diagnostics)
                {
                    _solutionEntries.Add(new ErrorListEntry(
                        "__solution__",
                        d.FilePath,
                        Path.GetFileName(d.FilePath),
                        d.Line,
                        d.Column,
                        d.Severity,
                        d.Id,
                        d.Message));
                }
            }

            // Merge solution diagnostics under keys not already tracked by an open document.
            var staleKeys = _entriesByDocument.Keys.Where(k => k.StartsWith("swea:", StringComparison.Ordinal)).ToList();
            foreach (var k in staleKeys)
            {
                _entriesByDocument.Remove(k);
            }

            foreach (var grp in _solutionEntries.GroupBy(e => e.FilePath ?? string.Empty, StringComparer.OrdinalIgnoreCase))
            {
                if (!string.IsNullOrWhiteSpace(grp.Key) && !_entriesByDocument.ContainsKey(grp.Key))
                {
                    _entriesByDocument[$"swea:{grp.Key}"] = grp.ToList();
                }
            }

            Refresh();
        });
    }
    private readonly StackPanel _rowsPanel = new() { Spacing = 2, Margin = new Thickness(6, 4) };
    private readonly TextBlock _emptyText = new() { FontSize = 12, Margin = new Thickness(12, 10) };
    private readonly ToggleButtonWrapper _errorsToggle;
    private readonly ToggleButtonWrapper _warningsToggle;
    private readonly ToggleButtonWrapper _infoToggle;
    private readonly TextBox _filterBox;
    private bool _showErrors = true;
    private bool _showWarnings = true;
    private bool _showInfo = true;

    public event EventHandler<(string FilePath, int Line, int Column)>? NavigateRequested;

    public ErrorListPanel()
    {
        _emptyText.Classes.Add("muted");

        _errorsToggle = new ToggleButtonWrapper(() =>
        {
            _showErrors = !_showErrors;
            Refresh();
        });
        _warningsToggle = new ToggleButtonWrapper(() =>
        {
            _showWarnings = !_showWarnings;
            Refresh();
        });
        _infoToggle = new ToggleButtonWrapper(() =>
        {
            _showInfo = !_showInfo;
            Refresh();
        });

        _filterBox = new TextBox
        {
            Classes = { "shadcn" },
            Width = 200,
            Height = 26,
            FontSize = 11.5,
            Padding = new Thickness(8, 3),
            Watermark = "Filter..."
        };
        _filterBox.TextChanged += (_, _) => Refresh();

        var copyAllBtn = new Button
        {
            Classes = { "ghost" },
            Height = 26,
            Padding = new Thickness(8, 2),
            FontSize = 11.5,
            Content = "Copy All"
        };
        copyAllBtn.Click += (_, _) => _ = CopyAllVisibleAsync();

        var clearBtn = new Button
        {
            Classes = { "ghost" },
            Height = 26,
            Padding = new Thickness(8, 2),
            FontSize = 11.5,
            Content = "Clear"
        };
        clearBtn.Click += (_, _) => ClearAll();

        var leftToolbar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                _errorsToggle.Button,
                _warningsToggle.Button,
                _infoToggle.Button
            }
        };

        var rightToolbar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _filterBox, copyAllBtn, clearBtn }
        };

        var toolbarGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            Margin = new Thickness(8, 6)
        };
        Grid.SetColumn(leftToolbar, 0);
        Grid.SetColumn(rightToolbar, 1);
        toolbarGrid.Children.Add(leftToolbar);
        toolbarGrid.Children.Add(rightToolbar);

        var toolbarBorder = new Border
        {
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = toolbarGrid
        };
        toolbarBorder.Bind(Border.BorderBrushProperty, toolbarBorder.GetResourceObservable("Theme.Border"));

        var contentHost = new Grid();
        contentHost.Children.Add(new ScrollViewer { Content = _rowsPanel });
        contentHost.Children.Add(_emptyText);

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        Grid.SetRow(toolbarBorder, 0);
        Grid.SetRow(contentHost, 1);
        root.Children.Add(toolbarBorder);
        root.Children.Add(contentHost);
        Content = root;

        Loc.LanguageChanged += OnLanguageChanged;
        ApplyLocalization();
        Refresh();
    }

    private void OnLanguageChanged(object? sender, string languageCode) =>
        Dispatcher.UIThread.Post(() =>
        {
            ApplyLocalization();
            Refresh();
        });

    private void ApplyLocalization()
    {
        _filterBox.Watermark = Loc.Get("errors.filterWatermark");
        _emptyText.Text = Loc.Get("errors.empty");
    }

    public void UpdateDocumentDiagnostics(IDocument document, IReadOnlyList<DiagnosticItem> diagnostics)
    {
        if (document is null)
        {
            return;
        }

        var key = !string.IsNullOrWhiteSpace(document.FilePath) ? document.FilePath : document.Id;
        var fileName = !string.IsNullOrWhiteSpace(document.FilePath)
            ? Path.GetFileName(document.FilePath)
            : document.Id;

        var list = new List<ErrorListEntry>(diagnostics.Count);
        foreach (var diag in diagnostics)
        {
            var (line, col) = ComputeLineAndColumn(document, diag.Start);
            list.Add(new ErrorListEntry(
                key,
                document.FilePath,
                fileName,
                line,
                col,
                diag.Severity,
                diag.Id,
                diag.Message));
        }

        Dispatcher.UIThread.Post(() =>
        {
            if (list.Count == 0)
            {
                _entriesByDocument.Remove(key);
            }
            else
            {
                _entriesByDocument[key] = list;
            }

            Refresh();
        });
    }

    public void ClearAll()
    {
        _entriesByDocument.Clear();
        Refresh();
    }

    public void Refresh()
    {
        var all = _entriesByDocument.Values
            .SelectMany(x => x)
            .OrderBy(e => e.Severity switch
            {
                DiagnosticSeverity.Error => 0,
                DiagnosticSeverity.Warning => 1,
                _ => 2
            })
            .ThenBy(e => e.FileName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(e => e.Line)
            .ThenBy(e => e.Column)
            .ToList();

        var errorCount = all.Count(e => e.Severity == DiagnosticSeverity.Error);
        var warningCount = all.Count(e => e.Severity == DiagnosticSeverity.Warning);
        var infoCount = all.Count(e => e.Severity == DiagnosticSeverity.Info);

        _errorsToggle.Update($"{Loc.Get("errors.errors")} ({errorCount})", _showErrors, "Token.Diagnostic.Error");
        _warningsToggle.Update($"{Loc.Get("errors.warnings")} ({warningCount})", _showWarnings, "Token.Diagnostic.Warning");
        _infoToggle.Update($"{Loc.Get("errors.info")} ({infoCount})", _showInfo, "Token.Diagnostic.Info");

        var query = _filterBox.Text?.Trim() ?? string.Empty;
        var filtered = all.Where(e =>
        {
            if (e.Severity == DiagnosticSeverity.Error && !_showErrors) return false;
            if (e.Severity == DiagnosticSeverity.Warning && !_showWarnings) return false;
            if (e.Severity == DiagnosticSeverity.Info && !_showInfo) return false;
            if (query.Length > 0)
            {
                return e.Message.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                       (e.Code?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false) ||
                       e.FileName.Contains(query, StringComparison.OrdinalIgnoreCase);
            }

            return true;
        }).ToList();

        _rowsPanel.Children.Clear();
        _emptyText.IsVisible = filtered.Count == 0;

        foreach (var entry in filtered)
        {
            _rowsPanel.Children.Add(BuildRow(entry));
        }
    }

    private Control BuildRow(ErrorListEntry entry)
    {
        var (badgeText, colorKey) = entry.Severity switch
        {
            DiagnosticSeverity.Error => ("✕", "Token.Diagnostic.Error"),
            DiagnosticSeverity.Warning => ("▲", "Token.Diagnostic.Warning"),
            _ => ("i", "Token.Diagnostic.Info")
        };

        var icon = new TextBlock
        {
            Text = badgeText,
            FontSize = 11.5,
            FontWeight = FontWeight.Bold,
            Width = 18,
            TextAlignment = TextAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = Application.Current?.FindResource(colorKey) as IBrush
        };

        var codeText = new TextBlock
        {
            Text = entry.Code ?? string.Empty,
            FontSize = 11,
            Width = 68,
            Classes = { "muted" },
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };

        var msgText = new TextBlock
        {
            Text = entry.Message,
            FontSize = 11.5,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 0, 10, 0)
        };

        var locText = new TextBlock
        {
            Text = $"{entry.FileName} ({entry.Line}:{entry.Column})",
            FontSize = 11,
            Classes = { "muted" },
            VerticalAlignment = VerticalAlignment.Center
        };

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto") };
        Grid.SetColumn(icon, 0);
        Grid.SetColumn(codeText, 1);
        Grid.SetColumn(msgText, 2);
        Grid.SetColumn(locText, 3);
        grid.Children.Add(icon);
        grid.Children.Add(codeText);
        grid.Children.Add(msgText);
        grid.Children.Add(locText);

        var rowBtn = new Button
        {
            Classes = { "ghost" },
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(6, 4),
            Content = grid
        };
        var fullText = FormatEntry(entry);
        ToolTip.SetTip(rowBtn, fullText);
        rowBtn.ContextMenu = BuildRowContextMenu(entry, fullText);
        rowBtn.Click += (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(entry.FilePath))
            {
                NavigateRequested?.Invoke(this, (entry.FilePath, entry.Line, entry.Column));
            }
        };

        return rowBtn;
    }

    private ContextMenu BuildRowContextMenu(ErrorListEntry entry, string fullText)
    {
        var menu = new ContextMenu();
        menu.Items.Add(CreateMenuItem(Loc.Get("errors.ctx.copyMessage"), () => _ = CopyTextAsync(entry.Message)));
        menu.Items.Add(CreateMenuItem(Loc.Get("errors.ctx.copyFull"), () => _ = CopyTextAsync(fullText)));
        if (!string.IsNullOrWhiteSpace(entry.FilePath))
        {
            menu.Items.Add(CreateMenuItem(Loc.Get("errors.ctx.copyPath"), () => _ = CopyTextAsync(entry.FilePath)));
            menu.Items.Add(new Separator());
            menu.Items.Add(CreateMenuItem(Loc.Get("errors.ctx.goTo"), () =>
                NavigateRequested?.Invoke(this, (entry.FilePath, entry.Line, entry.Column))));
        }

        return menu;
    }

    private static MenuItem CreateMenuItem(string header, Action action)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => action();
        return item;
    }

    private static string FormatEntry(ErrorListEntry entry) =>
        $"{entry.Severity} {entry.Code}: {entry.Message} ({entry.FilePath ?? entry.FileName}:{entry.Line}:{entry.Column})";

    private async Task CopyAllVisibleAsync()
    {
        var query = _filterBox.Text?.Trim() ?? string.Empty;
        var lines = _entriesByDocument.Values
            .SelectMany(x => x)
            .Where(e =>
                (e.Severity != DiagnosticSeverity.Error || _showErrors) &&
                (e.Severity != DiagnosticSeverity.Warning || _showWarnings) &&
                (e.Severity != DiagnosticSeverity.Info || _showInfo) &&
                (query.Length == 0 ||
                 e.Message.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                 (e.Code?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false) ||
                 e.FileName.Contains(query, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(e => e.Severity)
            .ThenBy(e => e.FileName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(e => e.Line)
            .Select(FormatEntry)
            .ToList();

        if (lines.Count > 0)
        {
            await CopyTextAsync(string.Join(Environment.NewLine, lines));
        }
    }

    private async Task CopyTextAsync(string text)
    {
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is not null)
        {
            await clipboard.SetTextAsync(text);
        }
    }

    private static (int Line, int Column) ComputeLineAndColumn(IDocument document, int offset)
    {
        var text = document.GetText();
        var clamped = Math.Clamp(offset, 0, text.Length);
        var line = 1;
        var col = 1;
        for (var i = 0; i < clamped; i++)
        {
            if (text[i] == '\n')
            {
                line++;
                col = 1;
            }
            else if (text[i] != '\r')
            {
                col++;
            }
        }

        return (line, col);
    }

    private sealed class ToggleButtonWrapper
    {
        public Button Button { get; }

        public ToggleButtonWrapper(Action onClick)
        {
            Button = new Button
            {
                Classes = { "secondary" },
                Height = 26,
                Padding = new Thickness(10, 2),
                FontSize = 11.5
            };
            Button.Click += (_, _) => onClick();
        }

        public void Update(string text, bool isActive, string accentColorKey)
        {
            Button.Content = text;
            Button.Opacity = isActive ? 1.0 : 0.45;
            Button.Foreground = isActive
                ? Application.Current?.FindResource(accentColorKey) as IBrush
                : Application.Current?.FindResource("Theme.MutedForeground") as IBrush;
        }
    }
}
