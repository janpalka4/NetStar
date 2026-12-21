using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using NetStar.Core.Editor;
using NetStar.Core.Search;

namespace NetStar.Avalonia.Controls.Editor;

/// <summary>
/// Visual Studio-style floating Find and Replace panel anchored in the top-right corner of the editor.
/// Supports Current File, Current Project, and Solution scopes with toggleable Match Case, Whole Word, and Regex.
/// Uses exclusively semantic shadcn theme tokens.
/// </summary>
public sealed class FindReplaceOverlay : UserControl
{
    private readonly FindReplaceService _service = new();
    private readonly TextBox _findBox;
    private readonly TextBox _replaceBox;
    private readonly Button _toggleReplaceBtn;
    private readonly StackPanel _replaceRow;
    private readonly ToggleButton _matchCaseBtn;
    private readonly ToggleButton _wholeWordBtn;
    private readonly ToggleButton _regexBtn;
    private readonly ComboBox _scopeCombo;
    private readonly TextBlock _countText;
    private readonly TextBlock _errorText;
    private readonly ListBox _multiFileResults;
    private readonly Border _multiFileResultsBorder;

    private Func<string?>? _getWorkspaceRoot;
    private Func<TextDocument?>? _getActiveDocument;
    private Func<IReadOnlyDictionary<string, string>>? _getOpenDocuments;
    private Func<IReadOnlyList<PendingFileReplacement>, Task>? _applyPendingReplacements;
    private Action<int, int>? _selectInActiveEditor;
    private Func<string, int, int, Task>? _navigateToMatch;

    private List<FindMatch> _matches = [];
    private int _currentIndex = -1;
    private CancellationTokenSource? _searchCts;
    private CancellationTokenSource? _debounceCts;

    public FindReplaceOverlay()
    {
        HorizontalAlignment = HorizontalAlignment.Right;
        VerticalAlignment = VerticalAlignment.Top;
        Margin = new Thickness(0, 8, 22, 0);
        IsVisible = false;

        _toggleReplaceBtn = MakeIconBtn("▸", "Toggle Replace (Ctrl+H)");
        _toggleReplaceBtn.Click += (_, _) => SetReplaceExpanded(!_replaceRow!.IsVisible);

        _findBox = new TextBox
        {
            Watermark = "Find",
            FontSize = 12,
            MinWidth = 170,
            VerticalAlignment = VerticalAlignment.Center
        };
        _findBox.TextChanged += (_, _) => ScheduleSearch();

        _matchCaseBtn = MakeToggleBtn("Aa", "Match Case (compare case)");
        _wholeWordBtn = MakeToggleBtn("W", "Match Whole Word");
        _regexBtn = MakeToggleBtn(".*", "Use Regular Expression");

        _matchCaseBtn.IsCheckedChanged += (_, _) => ScheduleSearch(immediate: true);
        _wholeWordBtn.IsCheckedChanged += (_, _) => ScheduleSearch(immediate: true);
        _regexBtn.IsCheckedChanged += (_, _) => ScheduleSearch(immediate: true);

        var prevBtn = MakeIconBtn("↑", "Previous Match (Shift+Enter)");
        prevBtn.Click += (_, _) => NavigateRelative(-1);

        var nextBtn = MakeIconBtn("↓", "Next Match (Enter)");
        nextBtn.Click += (_, _) => NavigateRelative(1);

        var closeBtn = MakeIconBtn("✕", "Close (Esc)");
        closeBtn.Click += (_, _) => Close();

        var findRow = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto,Auto,Auto,Auto,Auto")
        };
        _findBox.Margin = new Thickness(4, 0, 4, 0);
        Grid.SetColumn(_toggleReplaceBtn, 0);
        Grid.SetColumn(_findBox, 1);
        Grid.SetColumn(_matchCaseBtn, 2);
        Grid.SetColumn(_wholeWordBtn, 3);
        Grid.SetColumn(_regexBtn, 4);
        Grid.SetColumn(prevBtn, 5);
        Grid.SetColumn(nextBtn, 6);
        Grid.SetColumn(closeBtn, 7);
        findRow.Children.Add(_toggleReplaceBtn);
        findRow.Children.Add(_findBox);
        findRow.Children.Add(_matchCaseBtn);
        findRow.Children.Add(_wholeWordBtn);
        findRow.Children.Add(_regexBtn);
        findRow.Children.Add(prevBtn);
        findRow.Children.Add(nextBtn);
        findRow.Children.Add(closeBtn);

        _replaceBox = new TextBox
        {
            Watermark = "Replace",
            FontSize = 12,
            MinWidth = 170,
            VerticalAlignment = VerticalAlignment.Center
        };

        var replaceOneBtn = new Button
        {
            Content = "Replace",
            Classes = { "secondary" },
            FontSize = 11,
            MinHeight = 24,
            Padding = new Thickness(8, 2),
            VerticalContentAlignment = VerticalAlignment.Center,
            HorizontalContentAlignment = HorizontalAlignment.Center
        };
        replaceOneBtn.Click += (_, _) => ReplaceCurrent();

        var replaceAllBtn = new Button
        {
            Content = "Replace All",
            Classes = { "primary" },
            FontSize = 11,
            MinHeight = 24,
            Padding = new Thickness(8, 2),
            VerticalContentAlignment = VerticalAlignment.Center,
            HorizontalContentAlignment = HorizontalAlignment.Center
        };
        replaceAllBtn.Click += async (_, _) => await ReplaceAllAsync();

        var replaceGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto") };
        _replaceBox.Margin = new Thickness(26, 0, 4, 0);
        replaceOneBtn.Margin = new Thickness(0, 0, 4, 0);
        Grid.SetColumn(_replaceBox, 0);
        Grid.SetColumn(replaceOneBtn, 1);
        Grid.SetColumn(replaceAllBtn, 2);
        replaceGrid.Children.Add(_replaceBox);
        replaceGrid.Children.Add(replaceOneBtn);
        replaceGrid.Children.Add(replaceAllBtn);

        _replaceRow = new StackPanel
        {
            IsVisible = false,
            Margin = new Thickness(0, 4, 0, 0),
            Children = { replaceGrid }
        };

        _scopeCombo = new ComboBox
        {
            FontSize = 11,
            MinHeight = 24,
            MinWidth = 132,
            Padding = new Thickness(8, 2),
            ItemsSource = new[] { "Current File", "Current Project", "Solution" },
            SelectedIndex = 0,
            VerticalAlignment = VerticalAlignment.Center
        };
        _scopeCombo.SelectionChanged += (_, _) => ScheduleSearch(immediate: true);

        _countText = new TextBlock
        {
            Text = "No results",
            Classes = { "muted" },
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right
        };

        var metaRow = new DockPanel { LastChildFill = true, Margin = new Thickness(26, 4, 0, 0) };
        DockPanel.SetDock(_scopeCombo, Dock.Left);
        metaRow.Children.Add(_scopeCombo);
        metaRow.Children.Add(_countText);

        _errorText = new TextBlock
        {
            FontSize = 11,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(26, 3, 0, 0),
            IsVisible = false
        };
        _errorText.Bind(TextBlock.ForegroundProperty, _errorText.GetResourceObservable("Token.Diagnostic.Error"));

        _multiFileResults = new ListBox
        {
            MaxHeight = 200,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(2)
        };
        _multiFileResults.Bind(BackgroundProperty, _multiFileResults.GetResourceObservable("Theme.Background"));
        _multiFileResults.SelectionChanged += async (_, _) =>
        {
            if (_multiFileResults.SelectedItem is ListBoxItem { Tag: FindMatch match } && _navigateToMatch is not null)
            {
                await _navigateToMatch(match.FilePath, match.Offset, match.Length);
            }
        };

        _multiFileResultsBorder = new Border
        {
            IsVisible = false,
            Margin = new Thickness(0, 6, 0, 0),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            ClipToBounds = true,
            Child = _multiFileResults
        };
        _multiFileResultsBorder.Bind(Border.BorderBrushProperty, _multiFileResultsBorder.GetResourceObservable("Theme.Border"));

        var contentStack = new StackPanel
        {
            Spacing = 2,
            Children = { findRow, _replaceRow, metaRow, _errorText, _multiFileResultsBorder }
        };

        var card = new Border
        {
            Width = 430,
            Padding = new Thickness(8),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Child = contentStack
        };
        card.Bind(Border.BackgroundProperty, card.GetResourceObservable("Theme.Card"));
        card.Bind(Border.BorderBrushProperty, card.GetResourceObservable("Theme.Border"));

        Content = card;

        AddHandler(KeyDownEvent, OnOverlayKeyDown, RoutingStrategies.Tunnel);
    }

    public void Attach(
        Func<string?> getWorkspaceRoot,
        Func<TextDocument?> getActiveDocument,
        Func<IReadOnlyDictionary<string, string>> getOpenDocuments,
        Func<IReadOnlyList<PendingFileReplacement>, Task> applyPendingReplacements,
        Action<int, int> selectInActiveEditor,
        Func<string, int, int, Task> navigateToMatch)
    {
        _getWorkspaceRoot = getWorkspaceRoot;
        _getActiveDocument = getActiveDocument;
        _getOpenDocuments = getOpenDocuments;
        _applyPendingReplacements = applyPendingReplacements;
        _selectInActiveEditor = selectInActiveEditor;
        _navigateToMatch = navigateToMatch;
    }

    public void Open(bool expandReplace, string? initialQuery = null)
    {
        IsVisible = true;
        SetReplaceExpanded(expandReplace);

        if (!string.IsNullOrEmpty(initialQuery) && !initialQuery.Contains('\n'))
        {
            _findBox.Text = initialQuery;
        }

        Dispatcher.UIThread.Post(() =>
        {
            _findBox.Focus();
            _findBox.SelectAll();
        });

        ScheduleSearch(immediate: true);
    }

    public void Close()
    {
        _debounceCts?.Cancel();
        _searchCts?.Cancel();
        IsVisible = false;
    }

    private void SetReplaceExpanded(bool expanded)
    {
        _replaceRow.IsVisible = expanded;
        _toggleReplaceBtn.Content = expanded ? "▾" : "▸";
    }

    private FindScope CurrentScope => _scopeCombo.SelectedIndex switch
    {
        1 => FindScope.CurrentProject,
        2 => FindScope.Solution,
        _ => FindScope.CurrentFile
    };

    private FindOptions CurrentOptions => new(
        Pattern: _findBox.Text ?? string.Empty,
        MatchCase: _matchCaseBtn.IsChecked == true,
        WholeWord: _wholeWordBtn.IsChecked == true,
        UseRegex: _regexBtn.IsChecked == true,
        Scope: CurrentScope);

    private void OnOverlayKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
        else if (e.Key == Key.Enter && (_findBox.IsFocused || _replaceBox.IsFocused))
        {
            e.Handled = true;
            if (_replaceBox.IsFocused)
            {
                ReplaceCurrent();
            }
            else
            {
                NavigateRelative(e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : 1);
            }
        }
    }

    private void ScheduleSearch(bool immediate = false)
    {
        if (!IsVisible)
        {
            return;
        }

        _debounceCts?.Cancel();
        _debounceCts?.Dispose();
        _debounceCts = new CancellationTokenSource();
        var token = _debounceCts.Token;

        if (immediate)
        {
            _ = ExecuteSearchAsync();
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(120, token).ConfigureAwait(false);
                if (!token.IsCancellationRequested)
                {
                    await Dispatcher.UIThread.InvokeAsync(() => _ = ExecuteSearchAsync());
                }
            }
            catch (OperationCanceledException)
            {
                // Superseded by newer input.
            }
        }, token);
    }

    private async Task ExecuteSearchAsync()
    {
        _searchCts?.Cancel();
        _searchCts?.Dispose();
        _searchCts = new CancellationTokenSource();
        var token = _searchCts.Token;

        var options = CurrentOptions;
        if (string.IsNullOrEmpty(options.Pattern))
        {
            _matches = [];
            _currentIndex = -1;
            _errorText.IsVisible = false;
            _countText.Text = "No results";
            _multiFileResultsBorder.IsVisible = false;
            return;
        }

        var doc = _getActiveDocument?.Invoke();
        var root = _getWorkspaceRoot?.Invoke();
        var activeText = doc?.GetText();

        try
        {
            var (matches, error) = await _service.FindAsync(options, root, doc?.FilePath, activeText, token);
            if (token.IsCancellationRequested)
            {
                return;
            }

            if (error is not null)
            {
                _errorText.Text = error;
                _errorText.IsVisible = true;
                _matches = [];
                _currentIndex = -1;
                _countText.Text = "Invalid pattern";
                _multiFileResultsBorder.IsVisible = false;
                return;
            }

            _errorText.IsVisible = false;
            _matches = [.. matches];
            if (_matches.Count == 0)
            {
                _currentIndex = -1;
                _countText.Text = "No results";
                _multiFileResultsBorder.IsVisible = false;
                return;
            }

            _currentIndex = 0;
            UpdateCountLabel();

            if (options.Scope == FindScope.CurrentFile)
            {
                _multiFileResultsBorder.IsVisible = false;
                _selectInActiveEditor?.Invoke(_matches[0].Offset, _matches[0].Length);
            }
            else
            {
                var items = _matches.Take(200).Select(BuildMatchItem).ToList();
                _multiFileResults.ItemsSource = items;
                _multiFileResultsBorder.IsVisible = true;
            }
        }
        catch (OperationCanceledException)
        {
            // Superseded.
        }
    }

    private void NavigateRelative(int delta)
    {
        if (_matches.Count == 0)
        {
            return;
        }

        _currentIndex = (_currentIndex + delta + _matches.Count) % _matches.Count;
        UpdateCountLabel();
        var match = _matches[_currentIndex];

        if (CurrentScope == FindScope.CurrentFile)
        {
            _selectInActiveEditor?.Invoke(match.Offset, match.Length);
        }
        else if (_navigateToMatch is not null)
        {
            _ = _navigateToMatch(match.FilePath, match.Offset, match.Length);
        }
    }

    private void ReplaceCurrent()
    {
        var doc = _getActiveDocument?.Invoke();
        if (doc is null || _matches.Count == 0 || _currentIndex < 0)
        {
            return;
        }

        var options = CurrentOptions;
        if (!FindReplaceService.TryBuildRegex(options, out var regex, out _) || regex is null)
        {
            return;
        }

        var match = _matches[_currentIndex];
        if (!string.IsNullOrEmpty(doc.FilePath) &&
            !string.Equals(Path.GetFullPath(doc.FilePath), Path.GetFullPath(match.FilePath), StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var original = doc.GetText(match.Offset, match.Length);
        var (replaced, count) = _service.ReplaceInText(original, regex, _replaceBox.Text ?? string.Empty, options.UseRegex);
        if (count > 0)
        {
            doc.Replace(match.Offset, match.Length, replaced);
            _ = ExecuteSearchAsync();
        }
    }

    private async Task ReplaceAllAsync()
    {
        var options = CurrentOptions;
        var doc = _getActiveDocument?.Invoke();
        var root = _getWorkspaceRoot?.Invoke();
        var replacement = _replaceBox.Text ?? string.Empty;

        var openDocs = _getOpenDocuments?.Invoke();
        var (summary, error) = await _service.ReplaceAllAsync(options, replacement, root, doc?.FilePath, doc?.GetText(), openDocs);
        if (error is not null)
        {
            _errorText.Text = error;
            _errorText.IsVisible = true;
            return;
        }

        if (summary.PendingReplacements.Count > 0 && _applyPendingReplacements is not null)
        {
            await _applyPendingReplacements(summary.PendingReplacements);
        }

        _errorText.IsVisible = false;
        _countText.Text = summary.TotalReplacements == 0
            ? "0 replaced"
            : $"Replaced {summary.TotalReplacements} in {summary.FilesModified} file(s) (unsaved)";
        _matches = [];
        _currentIndex = -1;
        _multiFileResultsBorder.IsVisible = false;
    }

    private void UpdateCountLabel()
    {
        _countText.Text = _matches.Count == 0
            ? "No results"
            : $"{_currentIndex + 1} of {_matches.Count}";
    }

    private static ListBoxItem BuildMatchItem(FindMatch match)
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var preview = new TextBlock
        {
            Text = match.LinePreview,
            FontSize = 11,
            FontFamily = new FontFamily("JetBrains Mono, Cascadia Mono, Consolas, monospace"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        var loc = new TextBlock
        {
            Text = $"{match.RelativePath}:{match.Line}",
            Classes = { "muted" },
            FontSize = 10.5,
            Margin = new Thickness(8, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(preview, 0);
        Grid.SetColumn(loc, 1);
        row.Children.Add(preview);
        row.Children.Add(loc);

        return new ListBoxItem
        {
            Tag = match,
            Padding = new Thickness(6, 3),
            Content = row
        };
    }

    private static Button MakeIconBtn(string text, string tooltip)
    {
        var btn = new Button
        {
            Content = text,
            Classes = { "ghost" },
            FontSize = 11,
            MinWidth = 22,
            MinHeight = 24,
            Padding = new Thickness(4, 2),
            VerticalAlignment = VerticalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            HorizontalContentAlignment = HorizontalAlignment.Center
        };
        ToolTip.SetTip(btn, tooltip);
        return btn;
    }

    private static ToggleButton MakeToggleBtn(string text, string tooltip)
    {
        var btn = new ToggleButton
        {
            Content = text,
            FontSize = 10.5,
            FontWeight = FontWeight.SemiBold,
            MinWidth = 24,
            MinHeight = 24,
            Padding = new Thickness(4, 2),
            Margin = new Thickness(1, 0),
            VerticalAlignment = VerticalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            HorizontalContentAlignment = HorizontalAlignment.Center
        };
        ToolTip.SetTip(btn, tooltip);
        return btn;
    }
}
