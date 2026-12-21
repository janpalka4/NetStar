using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using NetStar.Core.Debug;

namespace NetStar.Avalonia.Controls.Debug;

/// <summary>
/// Displays parsed .NET exception stack traces with clickable file/line links.
/// Accepts stack traces pushed from the debugger ("Send to Stack Trace Explorer") or pasted directly from the clipboard.
/// </summary>
public sealed class StackTraceExplorerPanel : UserControl
{
    private readonly StackPanel _resultsPanel = new() { Spacing = 2, Margin = new Thickness(10, 8) };
    private readonly TextBlock _statusText = new()
    {
        Classes = { "muted" },
        FontSize = 11.5,
        VerticalAlignment = VerticalAlignment.Center,
        TextTrimming = TextTrimming.CharacterEllipsis
    };

    private string _currentStackTrace = string.Empty;

    public bool HasStackTrace => !string.IsNullOrWhiteSpace(_currentStackTrace);
    public event EventHandler<(string FilePath, int Line, int Column)>? NavigateRequested;

    public StackTraceExplorerPanel()
    {
        var pasteBtn = new Button
        {
            Content = "Paste from Clipboard",
            Classes = { "secondary" },
            Height = 26,
            Padding = new Thickness(10, 2),
            FontSize = 11.5,
            VerticalContentAlignment = VerticalAlignment.Center
        };
        pasteBtn.Click += async (_, _) => await TryLoadFromClipboardAsync(showHintIfEmpty: true);

        var clearBtn = new Button
        {
            Content = "Clear",
            Classes = { "ghost" },
            Height = 26,
            Padding = new Thickness(8, 2),
            FontSize = 11.5,
            VerticalContentAlignment = VerticalAlignment.Center
        };
        clearBtn.Click += (_, _) => Clear();

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { pasteBtn, clearBtn }
        };

        var headerDock = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(actions, Dock.Left);
        headerDock.Children.Add(actions);
        _statusText.Margin = new Thickness(10, 0, 0, 0);
        headerDock.Children.Add(_statusText);

        var topArea = new Border
        {
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(8, 6),
            Child = headerDock
        };
        topArea.Bind(Border.BorderBrushProperty, topArea.GetResourceObservable("Theme.Border"));

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        Grid.SetRow(topArea, 0);
        var scroller = new ScrollViewer
        {
            Content = _resultsPanel,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        Grid.SetRow(scroller, 1);
        root.Children.Add(topArea);
        root.Children.Add(scroller);
        Content = root;

        RenderEmptyState();
    }

    public void LoadStackTrace(string stackTrace)
    {
        _currentStackTrace = stackTrace ?? string.Empty;
        ParseAndRender();
    }

    public void Clear()
    {
        _currentStackTrace = string.Empty;
        _statusText.Text = string.Empty;
        RenderEmptyState();
    }

    public async Task<bool> TryLoadFromClipboardAsync(bool showHintIfEmpty = false)
    {
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is null)
        {
            if (showHintIfEmpty)
            {
                _statusText.Text = "Clipboard is not available.";
            }

            return false;
        }

        var text = await clipboard.GetTextAsync();
        if (string.IsNullOrWhiteSpace(text))
        {
            if (showHintIfEmpty)
            {
                _statusText.Text = "Clipboard is empty.";
            }

            return false;
        }

        var entries = StackTraceParser.Parse(text);
        if (entries.Count == 0 || !entries.Any(e => e.Kind is StackTraceEntryKind.ExceptionHeader or StackTraceEntryKind.Frame))
        {
            if (showHintIfEmpty)
            {
                _statusText.Text = "No .NET stack trace found in clipboard.";
            }

            return false;
        }

        LoadStackTrace(text);
        return true;
    }

    public void ParseAndRender()
    {
        _resultsPanel.Children.Clear();
        var entries = StackTraceParser.Parse(_currentStackTrace);
        if (entries.Count == 0)
        {
            RenderEmptyState();
            return;
        }

        var frameCount = entries.Count(e => e.Kind == StackTraceEntryKind.Frame);
        _statusText.Text = frameCount == 1 ? "1 frame" : $"{frameCount} frames";

        foreach (var entry in entries)
        {
            if (entry.Kind == StackTraceEntryKind.ExceptionHeader)
            {
                var header = new TextBlock
                {
                    Text = entry.IsInnerException ? $"---> {entry.ExceptionType}: {entry.ExceptionMessage}" : $"{entry.ExceptionType}: {entry.ExceptionMessage}",
                    FontSize = 12,
                    FontWeight = FontWeight.SemiBold,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, entry.IsInnerException ? 4 : 0, 0, 2)
                };
                header.Bind(TextBlock.ForegroundProperty, header.GetResourceObservable("Token.Diagnostic.Error"));
                _resultsPanel.Children.Add(header);
            }
            else if (entry.Kind == StackTraceEntryKind.Frame && entry.HasSourceLocation)
            {
                var btn = new Button
                {
                    Content = $"{entry.Method}   [{Path.GetFileName(entry.FilePath)}:{entry.Line}]",
                    Classes = { "ghost" },
                    HorizontalAlignment = HorizontalAlignment.Left,
                    FontSize = 11.5,
                    Padding = new Thickness(6, 2)
                };
                var file = entry.FilePath!;
                var line = entry.Line!.Value;
                btn.Click += (_, _) => NavigateRequested?.Invoke(this, (file, line, 1));
                _resultsPanel.Children.Add(btn);
            }
            else if (entry.Kind == StackTraceEntryKind.AsyncBoundary)
            {
                _resultsPanel.Children.Add(new TextBlock
                {
                    Text = entry.RawText,
                    Classes = { "muted" },
                    FontSize = 11,
                    Margin = new Thickness(8, 2)
                });
            }
            else
            {
                _resultsPanel.Children.Add(new TextBlock
                {
                    Text = entry.RawText,
                    Classes = { "muted" },
                    FontSize = 11.5,
                    Margin = new Thickness(6, 0)
                });
            }
        }
    }

    private void RenderEmptyState()
    {
        _resultsPanel.Children.Clear();
        _resultsPanel.Children.Add(new TextBlock
        {
            Text = "Send an exception from the debugger or click \"Paste from Clipboard\" to explore a .NET stack trace.",
            Classes = { "muted" },
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap
        });
    }
}
