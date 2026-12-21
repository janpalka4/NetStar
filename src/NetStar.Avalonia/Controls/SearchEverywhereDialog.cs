using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using NetStar.Core.Editor;
using NetStar.Core.Explorer;
using NetStar.Core.Search;
using NetStar.Sdk;

namespace NetStar.Avalonia.Controls;

/// <summary>
/// Rider-style Search Everywhere dialog (Ctrl+T) supporting Files, Symbols, and full-text search
/// across the active workspace. Styled exclusively with semantic shadcn theme tokens.
/// </summary>
public sealed class SearchEverywhereDialog : Window
{
    private readonly WorkspaceSearchService _searchService;
    private readonly string _workspaceRoot;
    private readonly LanguageProviderRegistry? _languageProviders;
    private readonly TextBox _queryBox;
    private readonly ListBox _resultsList;
    private readonly TextBlock _statusText;
    private readonly TextBlock _previewHeaderText;
    private readonly StackPanel _previewLinesPanel;
    private readonly ScrollViewer _previewScroller;
    private readonly Dictionary<WorkspaceSearchScope, Button> _tabButtons = [];

    private WorkspaceSearchScope _scope = WorkspaceSearchScope.All;
    private CancellationTokenSource? _searchCts;
    private CancellationTokenSource? _debounceCts;
    private CancellationTokenSource? _previewCts;
    private string? _lastPreviewKey;

    public SearchEverywhereDialog(
        WorkspaceSearchService searchService,
        string workspaceRoot,
        LanguageProviderRegistry? languageProviders = null)
    {
        _searchService = searchService;
        _workspaceRoot = workspaceRoot;
        _languageProviders = languageProviders;

        Title = "Search Everywhere";
        Width = 860;
        Height = 560;
        MinWidth = 560;
        MinHeight = 400;
        CanResize = true;
        SystemDecorations = SystemDecorations.BorderOnly;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        this.Bind(BackgroundProperty, this.GetResourceObservable("Theme.Background"));

        // Tab bar: All | Files | Symbols | Text
        var tabBar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center
        };

        foreach (var scope in new[] { WorkspaceSearchScope.All, WorkspaceSearchScope.Files, WorkspaceSearchScope.Symbols, WorkspaceSearchScope.Text })
        {
            var btn = new Button
            {
                Content = scope.ToString(),
                Classes = { scope == _scope ? "secondary" : "ghost" },
                FontSize = 11.5,
                MinHeight = 26,
                Padding = new Thickness(10, 3),
                VerticalContentAlignment = VerticalAlignment.Center,
                HorizontalContentAlignment = HorizontalAlignment.Center
            };
            btn.Click += (_, _) =>
            {
                SetScope(scope);
                _queryBox?.Focus();
            };
            _tabButtons[scope] = btn;
            tabBar.Children.Add(btn);
        }

        var hintText = new TextBlock
        {
            Text = "Tab: scope · ↑↓: navigate · Enter: open · Esc: close",
            Classes = { "muted" },
            FontSize = 10.5,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right
        };

        var topDock = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(tabBar, Dock.Left);
        topDock.Children.Add(tabBar);
        topDock.Children.Add(hintText);

        var topHeader = new Border
        {
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(12, 8),
            Child = topDock
        };
        topHeader.Bind(Border.BackgroundProperty, topHeader.GetResourceObservable("Theme.Card"));
        topHeader.Bind(Border.BorderBrushProperty, topHeader.GetResourceObservable("Theme.Border"));

        // Search input
        _queryBox = new TextBox
        {
            Watermark = "Search files, symbols, or text (e.g. sepc, Program, Login failed)…",
            FontSize = 13.5,
            Padding = new Thickness(10, 8),
            BorderThickness = new Thickness(0, 0, 0, 1),
            CornerRadius = new CornerRadius(0)
        };
        _queryBox.Bind(BackgroundProperty, _queryBox.GetResourceObservable("Theme.Card"));
        _queryBox.Bind(BorderBrushProperty, _queryBox.GetResourceObservable("Theme.Border"));
        _queryBox.TextChanged += (_, _) => ScheduleSearch();

        // Results list
        _resultsList = new ListBox
        {
            BorderThickness = new Thickness(0),
            Padding = new Thickness(4)
        };
        _resultsList.Bind(BackgroundProperty, _resultsList.GetResourceObservable("Theme.Background"));
        _resultsList.DoubleTapped += (_, _) => ConfirmSelection();
        _resultsList.SelectionChanged += (_, _) => SchedulePreviewUpdate();

        // Preview pane (bottom split, like Rider Search Everywhere)
        _previewHeaderText = new TextBlock
        {
            Text = "Preview",
            Classes = { "muted" },
            FontSize = 11,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };

        var previewHeader = new Border
        {
            BorderThickness = new Thickness(0, 1, 0, 1),
            Padding = new Thickness(12, 4),
            Child = _previewHeaderText
        };
        previewHeader.Bind(Border.BackgroundProperty, previewHeader.GetResourceObservable("Theme.Card"));
        previewHeader.Bind(Border.BorderBrushProperty, previewHeader.GetResourceObservable("Theme.Border"));

        _previewLinesPanel = new StackPanel { Spacing = 0, Margin = new Thickness(0, 4) };
        _previewScroller = new ScrollViewer
        {
            Content = _previewLinesPanel,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            AllowAutoHide = false
        };
        _previewScroller.Bind(BackgroundProperty, _previewScroller.GetResourceObservable("Editor.Background"));

        var previewHost = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        Grid.SetRow(previewHeader, 0);
        Grid.SetRow(_previewScroller, 1);
        previewHost.Children.Add(previewHeader);
        previewHost.Children.Add(_previewScroller);

        var splitter = new GridSplitter
        {
            Height = 4,
            ResizeDirection = GridResizeDirection.Rows,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        splitter.Bind(BackgroundProperty, splitter.GetResourceObservable("Theme.Border"));

        var splitArea = new Grid
        {
            RowDefinitions = new RowDefinitions("*,4,*")
        };
        splitArea.RowDefinitions[0].MinHeight = 120;
        splitArea.RowDefinitions[2].MinHeight = 130;
        Grid.SetRow(_resultsList, 0);
        Grid.SetRow(splitter, 1);
        Grid.SetRow(previewHost, 2);
        splitArea.Children.Add(_resultsList);
        splitArea.Children.Add(splitter);
        splitArea.Children.Add(previewHost);

        // Footer status bar
        _statusText = new TextBlock
        {
            Text = "Type to search across the workspace",
            Classes = { "muted" },
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center
        };

        var footer = new Border
        {
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(12, 5),
            Child = _statusText
        };
        footer.Bind(Border.BackgroundProperty, footer.GetResourceObservable("Theme.Card"));
        footer.Bind(Border.BorderBrushProperty, footer.GetResourceObservable("Theme.Border"));

        var rootGrid = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*,Auto") };
        Grid.SetRow(topHeader, 0);
        Grid.SetRow(_queryBox, 1);
        Grid.SetRow(splitArea, 2);
        Grid.SetRow(footer, 3);
        rootGrid.Children.Add(topHeader);
        rootGrid.Children.Add(_queryBox);
        rootGrid.Children.Add(splitArea);
        rootGrid.Children.Add(footer);

        var outerBorder = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            ClipToBounds = true,
            Child = rootGrid
        };
        outerBorder.Bind(Border.BorderBrushProperty, outerBorder.GetResourceObservable("Theme.Border"));
        outerBorder.Bind(Border.BackgroundProperty, outerBorder.GetResourceObservable("Theme.Background"));

        Content = outerBorder;

        AddHandler(KeyDownEvent, OnDialogKeyDown, RoutingStrategies.Tunnel);

        Opened += (_, _) =>
        {
            _queryBox.Focus();
            _ = RunSearchAsync(string.Empty);
        };
        Closed += (_, _) =>
        {
            _debounceCts?.Cancel();
            _debounceCts?.Dispose();
            _searchCts?.Cancel();
            _searchCts?.Dispose();
            _previewCts?.Cancel();
            _previewCts?.Dispose();
        };
    }

    private void SetScope(WorkspaceSearchScope scope)
    {
        if (_scope == scope)
        {
            return;
        }

        _scope = scope;
        foreach (var (s, btn) in _tabButtons)
        {
            btn.Classes.Set("secondary", s == _scope);
            btn.Classes.Set("ghost", s != _scope);
        }

        ScheduleSearch(immediate: true);
    }

    private void CycleScope(bool reverse)
    {
        var values = Enum.GetValues<WorkspaceSearchScope>();
        var idx = Array.IndexOf(values, _scope);
        var next = (idx + (reverse ? values.Length - 1 : 1)) % values.Length;
        SetScope(values[next]);
    }

    private void OnDialogKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close(null);
        }
        else if (e.Key == Key.Enter)
        {
            e.Handled = true;
            ConfirmSelection();
        }
        else if (e.Key == Key.Down)
        {
            e.Handled = true;
            MoveSelection(1);
        }
        else if (e.Key == Key.Up)
        {
            e.Handled = true;
            MoveSelection(-1);
        }
        else if (e.Key == Key.Tab)
        {
            e.Handled = true;
            CycleScope(reverse: e.KeyModifiers.HasFlag(KeyModifiers.Shift));
        }
    }

    private void MoveSelection(int delta)
    {
        var count = _resultsList.ItemCount;
        if (count == 0)
        {
            return;
        }

        var next = Math.Clamp(_resultsList.SelectedIndex + delta, 0, count - 1);
        _resultsList.SelectedIndex = next;
        _resultsList.ScrollIntoView(next);
    }

    private void ConfirmSelection()
    {
        if (_resultsList.SelectedItem is ListBoxItem { Tag: WorkspaceSearchResult result })
        {
            Close(result);
        }
    }

    private void ScheduleSearch(bool immediate = false)
    {
        _debounceCts?.Cancel();
        _debounceCts?.Dispose();
        _debounceCts = new CancellationTokenSource();
        var token = _debounceCts.Token;
        var query = _queryBox.Text ?? string.Empty;

        if (immediate)
        {
            _ = RunSearchAsync(query);
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(100, token).ConfigureAwait(false);
                if (!token.IsCancellationRequested)
                {
                    await Dispatcher.UIThread.InvokeAsync(() => _ = RunSearchAsync(query));
                }
            }
            catch (OperationCanceledException)
            {
                // Superseded by newer input.
            }
        }, token);
    }

    private async Task RunSearchAsync(string query)
    {
        _searchCts?.Cancel();
        _searchCts?.Dispose();
        _searchCts = new CancellationTokenSource();
        var token = _searchCts.Token;

        _statusText.Text = "Searching…";
        try
        {
            var results = await _searchService.SearchAsync(_workspaceRoot, query, _scope, token);
            if (token.IsCancellationRequested)
            {
                return;
            }

            var items = results.Select(BuildResultItem).ToList();
            _resultsList.ItemsSource = items;
            if (items.Count > 0)
            {
                _resultsList.SelectedIndex = 0;
            }

            _statusText.Text = items.Count == 0
                ? $"No matches for \"{query}\""
                : $"{items.Count} result(s) in {_scope}";
            SchedulePreviewUpdate();
        }
        catch (OperationCanceledException)
        {
            // Cancelled by a newer search.
        }
        catch (Exception ex)
        {
            _statusText.Text = $"Search error: {ex.Message}";
        }
    }

    private void SchedulePreviewUpdate()
    {
        _previewCts?.Cancel();
        _previewCts?.Dispose();
        _previewCts = new CancellationTokenSource();
        var token = _previewCts.Token;

        if (_resultsList.SelectedItem is not ListBoxItem { Tag: WorkspaceSearchResult result })
        {
            _lastPreviewKey = null;
            _previewHeaderText.Text = "Preview";
            _previewLinesPanel.Children.Clear();
            return;
        }

        var key = $"{result.FilePath}|{result.Line}";
        if (string.Equals(_lastPreviewKey, key, StringComparison.Ordinal))
        {
            return;
        }

        _ = LoadPreviewAsync(result, key, token);
    }

    private async Task LoadPreviewAsync(WorkspaceSearchResult result, string key, CancellationToken token)
    {
        const int radius = 150;
        const int maxLinesWithoutTarget = 300;
        const double lineHeight = 17.5;

        try
        {
            await Task.Delay(50, token).ConfigureAwait(false);
            var (startLine, lines, lineSpans) = await Task.Run(() =>
            {
                var buffer = new List<string>();
                using var reader = new StreamReader(result.FilePath);
                var target = result.Line > 0 ? result.Line : 1;
                var windowStart = result.Line > 0 ? Math.Max(1, target - radius) : 1;
                var windowEnd = result.Line > 0 ? target + radius : maxLinesWithoutTarget;

                var lineNo = 0;
                string? line;
                while ((line = reader.ReadLine()) is not null)
                {
                    token.ThrowIfCancellationRequested();
                    lineNo++;
                    if (lineNo < windowStart)
                    {
                        continue;
                    }

                    if (lineNo > windowEnd)
                    {
                        break;
                    }

                    buffer.Add(line.Replace("\t", "    "));
                }

                var spansByLine = ComputeSyntaxSpansByLine(result.FilePath, buffer);
                return (windowStart, buffer, spansByLine);
            }, token).ConfigureAwait(false);

            if (token.IsCancellationRequested)
            {
                return;
            }

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (token.IsCancellationRequested)
                {
                    return;
                }

                _lastPreviewKey = key;
                _previewHeaderText.Text = result.Line > 0
                    ? $"{result.RelativePath}:{result.Line}"
                    : result.RelativePath;

                var mono = new FontFamily("JetBrains Mono, Cascadia Mono, Consolas, monospace");
                var gutterWidth = Math.Max(34, (startLine + lines.Count).ToString().Length * 8 + 14);
                _previewLinesPanel.Children.Clear();

                var highlightedIndex = -1;
                for (var i = 0; i < lines.Count; i++)
                {
                    var lineNo = startLine + i;
                    var isTarget = result.Line > 0 && lineNo == result.Line;
                    if (isTarget)
                    {
                        highlightedIndex = i;
                    }

                    var lineRow = new Grid { ColumnDefinitions = new ColumnDefinitions($"{gutterWidth},*"), MinHeight = lineHeight };
                    var gutter = new TextBlock
                    {
                        Text = lineNo.ToString(),
                        FontFamily = mono,
                        FontSize = 11,
                        Classes = { "muted" },
                        HorizontalAlignment = HorizontalAlignment.Right,
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(0, 0, 10, 0)
                    };
                    var code = new TextBlock
                    {
                        FontFamily = mono,
                        FontSize = 11.5,
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(4, 0, 12, 0)
                    };
                    PopulateHighlightedInlines(code, lines[i], lineSpans[i]);
                    Grid.SetColumn(gutter, 0);
                    Grid.SetColumn(code, 1);
                    lineRow.Children.Add(gutter);
                    lineRow.Children.Add(code);

                    var lineHost = new Border
                    {
                        Child = lineRow,
                        BorderThickness = new Thickness(isTarget ? 2 : 0, 0, 0, 0)
                    };
                    if (isTarget)
                    {
                        lineHost.Bind(Border.BackgroundProperty, lineHost.GetResourceObservable("Theme.Accent"));
                        lineHost.Bind(Border.BorderBrushProperty, lineHost.GetResourceObservable("Token.Syntax.Type"));
                        code.FontWeight = FontWeight.Medium;
                    }

                    _previewLinesPanel.Children.Add(lineHost);
                }

                // Scroll to center the target line after layout pass.
                if (highlightedIndex >= 0)
                {
                    var targetY = Math.Max(0, highlightedIndex * lineHeight - _previewScroller.Viewport.Height * 0.4);
                    Dispatcher.UIThread.Post(() => _previewScroller.Offset = new Vector(0, targetY), DispatcherPriority.Loaded);
                }
                else
                {
                    _previewScroller.Offset = Vector.Zero;
                }
            });
        }
        catch (OperationCanceledException)
        {
            // Superseded by newer selection.
        }
        catch (Exception ex)
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                _previewHeaderText.Text = result.RelativePath;
                _previewLinesPanel.Children.Clear();
                _previewLinesPanel.Children.Add(new TextBlock
                {
                    Text = $"Preview unavailable: {ex.Message}",
                    Classes = { "muted" },
                    FontSize = 11.5,
                    Margin = new Thickness(12, 8)
                });
            });
        }
    }

    private List<(int Start, int Length, string Classification)>[] ComputeSyntaxSpansByLine(
        string filePath,
        List<string> lines)
    {
        var result = new List<(int Start, int Length, string Classification)>[lines.Count];
        for (var i = 0; i < lines.Count; i++)
        {
            result[i] = [];
        }

        if (_languageProviders is null || lines.Count == 0)
        {
            return result;
        }

        try
        {
            var fullText = string.Join('\n', lines);
            var previewDoc = new TextDocument(initialText: fullText, filePath: filePath, languageId: "plaintext");
            var provider = _languageProviders.GetForDocument(previewDoc);
            if (provider is null)
            {
                return result;
            }

            var lineStarts = new int[lines.Count];
            var offset = 0;
            for (var i = 0; i < lines.Count; i++)
            {
                lineStarts[i] = offset;
                offset += lines[i].Length + 1;
            }

            IReadOnlyList<HighlightSpan> mergedSpans = [];
            var chain = _languageProviders.GetHighlightChain(provider);
            foreach (var p in chain)
            {
                var syntax = p.SyntaxHighlightProvider;
                if (syntax is null)
                {
                    continue;
                }

                var layerSpans = HighlightSpanMerger.Normalize(syntax.GetSyntaxHighlights(previewDoc));
                mergedSpans = mergedSpans.Count == 0
                    ? layerSpans
                    : HighlightSpanMerger.Merge(mergedSpans, layerSpans);
            }

            foreach (var span in mergedSpans)
            {
                if (span.Length <= 0 || span.Start < 0 || span.Start >= fullText.Length)
                {
                    continue;
                }

                var end = Math.Min(fullText.Length, span.Start + span.Length);
                var lineIdx = Array.BinarySearch(lineStarts, span.Start);
                if (lineIdx < 0)
                {
                    lineIdx = ~lineIdx - 1;
                }

                while (lineIdx >= 0 && lineIdx < lines.Count)
                {
                    var lStart = lineStarts[lineIdx];
                    var lEnd = lStart + lines[lineIdx].Length;
                    if (lStart >= end)
                    {
                        break;
                    }

                    var segStart = Math.Max(span.Start, lStart) - lStart;
                    var segEnd = Math.Min(end, lEnd) - lStart;
                    if (segEnd > segStart)
                    {
                        result[lineIdx].Add((segStart, segEnd - segStart, span.Classification));
                    }

                    lineIdx++;
                }
            }

            for (var i = 0; i < result.Length; i++)
            {
                if (result[i].Count > 1)
                {
                    result[i].Sort((a, b) => a.Start.CompareTo(b.Start));
                }
            }
        }
        catch
        {
            // Fallback gracefully to unhighlighted text if a plugin throws.
        }

        return result;
    }

    private void PopulateHighlightedInlines(
        TextBlock target,
        string lineText,
        List<(int Start, int Length, string Classification)> spans)
    {
        if (spans.Count == 0 || lineText.Length == 0)
        {
            target.Text = lineText;
            return;
        }

        var inlines = target.Inlines;
        if (inlines is null)
        {
            target.Text = lineText;
            return;
        }

        var pos = 0;
        foreach (var (start, length, classification) in spans)
        {
            var clampedStart = Math.Clamp(start, pos, lineText.Length);
            var clampedEnd = Math.Clamp(start + length, clampedStart, lineText.Length);
            if (clampedStart > pos)
            {
                inlines.Add(new Run(lineText[pos..clampedStart]));
            }

            if (clampedEnd > clampedStart)
            {
                var run = new Run(lineText[clampedStart..clampedEnd]);
                var tokenKey = ClassificationToTokenKey(classification);
                if (ResolveResource<IBrush>(tokenKey) is { } brush)
                {
                    run.Foreground = brush;
                }

                inlines.Add(run);
            }

            pos = clampedEnd;
            if (pos >= lineText.Length)
            {
                break;
            }
        }

        if (pos < lineText.Length)
        {
            inlines.Add(new Run(lineText[pos..]));
        }
    }

    private static string ClassificationToTokenKey(string classification)
    {
        if (string.IsNullOrEmpty(classification))
        {
            return "Theme.Foreground";
        }

        var parts = classification.Split('.');
        for (var i = 0; i < parts.Length; i++)
        {
            if (parts[i].Length > 0)
            {
                parts[i] = char.ToUpperInvariant(parts[i][0]) + parts[i][1..];
            }
        }

        return "Token." + string.Join('.', parts);
    }

    private static readonly Geometry FallbackFileIcon = Geometry.Parse(
        "M14 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V8z M14 2v6h6");
    private static readonly Geometry TextMatchIcon = Geometry.Parse(
        "M4 6h16M4 12h12M4 18h8");

    private ListBoxItem BuildResultItem(WorkspaceSearchResult result)
    {
        var iconControl = BuildKindIcon(result);

        var locationSuffix = result.Line > 0 ? $":{result.Line}" : string.Empty;
        var titleBlock = new TextBlock
        {
            Text = result.Title,
            FontSize = 12,
            FontWeight = FontWeight.Medium,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };

        var pathBlock = new TextBlock
        {
            Text = result.RelativePath + locationSuffix,
            Classes = { "muted" },
            FontSize = 11,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right
        };

        var topLine = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        Grid.SetColumn(iconControl, 0);
        titleBlock.Margin = new Thickness(8, 0, 12, 0);
        Grid.SetColumn(titleBlock, 1);
        Grid.SetColumn(pathBlock, 2);
        topLine.Children.Add(iconControl);
        topLine.Children.Add(titleBlock);
        topLine.Children.Add(pathBlock);

        Control content;
        if (!string.IsNullOrWhiteSpace(result.Preview))
        {
            var previewBlock = new TextBlock
            {
                Text = result.Preview,
                Classes = { "muted" },
                FontSize = 10.5,
                FontFamily = new FontFamily("JetBrains Mono, Cascadia Mono, Consolas, monospace"),
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(26, 1, 0, 0)
            };
            content = new StackPanel
            {
                Spacing = 1,
                Children = { topLine, previewBlock }
            };
        }
        else
        {
            content = topLine;
        }

        return new ListBoxItem
        {
            Tag = result,
            Padding = new Thickness(8, 5),
            Content = content
        };
    }

    private Control BuildKindIcon(WorkspaceSearchResult result)
    {
        if (result.Kind == WorkspaceSearchResultKind.File)
        {
            var rawKey = FileSystemExplorerProvider.ResolveFileIconKey(result.Title);
            var normalized = NormalizeKey(rawKey);
            var geometry = ResolveResource<Geometry>($"Icon.{normalized}")
                           ?? ResolveResource<Geometry>("Icon.File")
                           ?? FallbackFileIcon;
            var brushKey = ResolveFileColorToken(result.Title, normalized);

            var pathIcon = new PathIcon
            {
                Data = geometry,
                Width = 14,
                Height = 14,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            pathIcon.Bind(PathIcon.ForegroundProperty, pathIcon.GetResourceObservable(brushKey));

            return new Border
            {
                Width = 18,
                Height = 18,
                VerticalAlignment = VerticalAlignment.Center,
                Child = pathIcon
            };
        }

        if (result.Kind == WorkspaceSearchResultKind.Text)
        {
            var pathIcon = new PathIcon
            {
                Data = TextMatchIcon,
                Width = 13,
                Height = 13,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            pathIcon.Bind(PathIcon.ForegroundProperty, pathIcon.GetResourceObservable("Token.Syntax.String"));

            return new Border
            {
                Width = 18,
                Height = 18,
                CornerRadius = new CornerRadius(4),
                VerticalAlignment = VerticalAlignment.Center,
                Child = pathIcon
            };
        }

        // Rider-style compact symbol glyph badge (C / I / E / M)
        var (glyph, token) = result.Kind switch
        {
            WorkspaceSearchResultKind.Type => ("C", "Token.Syntax.Type"),
            WorkspaceSearchResultKind.Interface => ("I", "Token.Syntax.Keyword"),
            WorkspaceSearchResultKind.Enum => ("E", "Token.Syntax.Number"),
            _ => ("M", "Token.Syntax.Method")
        };

        var badgeText = new TextBlock
        {
            Text = glyph,
            FontSize = 10,
            FontWeight = FontWeight.Bold,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        badgeText.Bind(TextBlock.ForegroundProperty, badgeText.GetResourceObservable(token));

        var badge = new Border
        {
            Width = 18,
            Height = 18,
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = badgeText
        };
        badge.Bind(Border.BackgroundProperty, badge.GetResourceObservable("Theme.Secondary"));
        badge.Bind(Border.BorderBrushProperty, badge.GetResourceObservable("Theme.Border"));
        return badge;
    }

    private string ResolveFileColorToken(string fileName, string normalizedIconKey)
    {
        if (ResolveResource<IBrush>($"Token.Icon.{normalizedIconKey}") is not null)
        {
            return $"Token.Icon.{normalizedIconKey}";
        }

        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        return ext switch
        {
            ".cs" or ".csx" => "Token.Syntax.Type",
            ".csproj" or ".sln" or ".slnx" or ".props" or ".targets" => "Token.Syntax.Keyword",
            ".json" or ".yml" or ".yaml" or ".toml" => "Token.Syntax.String",
            ".sql" or ".tsql" or ".pgsql" or ".plsql" => "Token.Syntax.Number",
            ".axaml" or ".xaml" or ".xml" or ".html" or ".svg" => "Token.Syntax.Method",
            ".md" or ".txt" => "Theme.Foreground",
            _ => "Theme.MutedForeground"
        };
    }

    private T? ResolveResource<T>(string key) where T : class
    {
        if (this.TryFindResource(key, ActualThemeVariant, out var val) && val is T typed)
            return typed;
        if (Application.Current?.TryFindResource(key, ActualThemeVariant, out var appVal) == true && appVal is T appTyped)
            return appTyped;
        return null;
    }

    private static string NormalizeKey(string key) =>
        string.IsNullOrEmpty(key) ? key : char.ToUpperInvariant(key[0]) + key[1..];
}
