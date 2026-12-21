using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using NetStar.Core.Sql;
using NetStar.Sdk;

namespace NetStar.Avalonia.Controls.Sql;

/// <summary>
/// Interactive SQL results &amp; entity data grid supporting pagination, inline cell editing,
/// adding/deleting rows, batch Apply Changes, transaction controls (Auto-commit / Manual commit),
/// and streaming export to CSV / JSON.
/// </summary>
public sealed class SqlResultsGridControl : UserControl
{
    private const int PageSize = 100;
    private readonly TextBlock _statusText = new() { Classes = { "muted" }, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _prevPageBtn = new() { Content = "‹ Prev", Classes = { "ghost" }, FontSize = 11, MinHeight = 26, Padding = new Thickness(6, 2), VerticalContentAlignment = VerticalAlignment.Center, IsVisible = false };
    private readonly Button _nextPageBtn = new() { Content = "Next ›", Classes = { "ghost" }, FontSize = 11, MinHeight = 26, Padding = new Thickness(6, 2), VerticalContentAlignment = VerticalAlignment.Center, IsVisible = false };
    private readonly CheckBox _autoCommitCheck = new() { Content = "Auto-commit", IsChecked = true, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _commitBtn = new() { Content = "Commit", Classes = { "secondary" }, FontSize = 11.5, MinHeight = 26, Padding = new Thickness(10, 3), VerticalAlignment = VerticalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center, IsEnabled = false };
    private readonly Button _rollbackBtn = new() { Content = "Rollback", Classes = { "ghost" }, FontSize = 11.5, MinHeight = 26, Padding = new Thickness(8, 3), VerticalAlignment = VerticalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center, IsEnabled = false };
    private readonly Button _applyBtn = new() { Content = "Apply Changes", Classes = { "primary" }, FontSize = 11.5, MinHeight = 26, Padding = new Thickness(10, 3), VerticalAlignment = VerticalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center, IsEnabled = false };
    private readonly Grid _gridTable = new();

    private SqlQueryResult? _lastResult;
    private DbTableDefinition? _boundTable;
    private IDatabaseConnection? _connection;
    private int _pageIndex;
    private readonly List<SqlRowMutation> _pendingMutations = [];

    public event EventHandler<bool>? AutoCommitChanged;

    public SqlResultsGridControl()
    {
        var addRowBtn = new Button { Content = "+ Row", Classes = { "ghost" }, FontSize = 11.5, MinHeight = 26, Padding = new Thickness(8, 3), VerticalAlignment = VerticalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center };
        addRowBtn.Click += (_, _) => AddEmptyRow();

        var exportCsvBtn = new Button { Content = "Export CSV", Classes = { "ghost" }, FontSize = 11.5, MinHeight = 26, Padding = new Thickness(8, 3), VerticalAlignment = VerticalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center };
        exportCsvBtn.Click += async (_, _) => await ExportAsync(isJson: false);

        var exportJsonBtn = new Button { Content = "Export JSON", Classes = { "ghost" }, FontSize = 11.5, MinHeight = 26, Padding = new Thickness(8, 3), VerticalAlignment = VerticalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center };
        exportJsonBtn.Click += async (_, _) => await ExportAsync(isJson: true);

        _autoCommitCheck.IsCheckedChanged += (_, _) => AutoCommitChanged?.Invoke(this, _autoCommitCheck.IsChecked == true);
        _commitBtn.Click += async (_, _) => await CommitAsync();
        _rollbackBtn.Click += async (_, _) => await RollbackAsync();
        _applyBtn.Click += async (_, _) => await ApplyMutationsAsync();

        _prevPageBtn.Click += (_, _) => { if (_pageIndex > 0) { _pageIndex--; RebuildGrid(); } };
        _nextPageBtn.Click += (_, _) =>
        {
            if (_lastResult is not null && (_pageIndex + 1) * PageSize < _lastResult.Rows.Count)
            {
                _pageIndex++;
                RebuildGrid();
            }
        };

        var leftBar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _autoCommitCheck, _commitBtn, _rollbackBtn, _statusText, _prevPageBtn, _nextPageBtn }
        };
        var rightBar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { addRowBtn, _applyBtn, exportCsvBtn, exportJsonBtn }
        };

        var headerDock = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(rightBar, Dock.Right);
        headerDock.Children.Add(rightBar);
        headerDock.Children.Add(leftBar);

        var toolbar = new Border
        {
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(8, 5),
            Child = headerDock
        };
        toolbar.Bind(Border.BorderBrushProperty, toolbar.GetResourceObservable("Theme.Border"));
        toolbar.Bind(Border.BackgroundProperty, toolbar.GetResourceObservable("Theme.Card"));

        var scroller = new ScrollViewer
        {
            Content = _gridTable,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        Grid.SetRow(toolbar, 0);
        Grid.SetRow(scroller, 1);
        root.Children.Add(toolbar);
        root.Children.Add(scroller);
        Content = root;
    }

    public void DisplayResult(SqlQueryResult result, IDatabaseConnection? connection = null, DbTableDefinition? table = null)
    {
        _lastResult = result;
        _connection = connection;
        _boundTable = table;
        _pageIndex = 0;
        _pendingMutations.Clear();
        _applyBtn.IsEnabled = false;
        UpdateTransactionButtons();

        RebuildGrid();
    }

    public void UpdateTransactionButtons()
    {
        var inTx = _connection?.IsInTransaction == true;
        _commitBtn.IsEnabled = inTx;
        _rollbackBtn.IsEnabled = inTx;
    }

    private void RebuildGrid()
    {
        _gridTable.Children.Clear();
        _gridTable.ColumnDefinitions.Clear();
        _gridTable.RowDefinitions.Clear();

        if (_lastResult is null || _lastResult.Columns.Count == 0)
        {
            _gridTable.Children.Add(new TextBlock
            {
                Text = _lastResult?.Message ?? "No rows returned.",
                Classes = { "muted" },
                FontSize = 12,
                Margin = new Thickness(12)
            });
            return;
        }

        var cols = _lastResult.Columns;
        var pkNames = _boundTable?.Columns.Where(c => c.IsPrimaryKey).Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase)
            ?? [];

        for (var c = 0; c < cols.Count; c++)
        {
            _gridTable.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        }
        _gridTable.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto)); // delete action

        _gridTable.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        for (var c = 0; c < cols.Count; c++)
        {
            var isPk = pkNames.Contains(cols[c].Name);
            var cell = new Border
            {
                BorderThickness = new Thickness(0, 0, 1, 1),
                Padding = new Thickness(8, 5),
                Child = new TextBlock
                {
                    Text = $"{(isPk ? "🔑 " : "")}{cols[c].Name}",
                    FontSize = 11.5,
                    FontWeight = FontWeight.SemiBold
                }
            };
            cell.Bind(Border.BackgroundProperty, cell.GetResourceObservable("Theme.Secondary"));
            cell.Bind(Border.BorderBrushProperty, cell.GetResourceObservable("Theme.Border"));
            Grid.SetRow(cell, 0);
            Grid.SetColumn(cell, c);
            _gridTable.Children.Add(cell);
        }

        var startRow = _pageIndex * PageSize;
        var endRow = Math.Min(_lastResult.Rows.Count, startRow + PageSize);
        var totalPages = Math.Max(1, (_lastResult.Rows.Count + PageSize - 1) / PageSize);
        _prevPageBtn.IsVisible = totalPages > 1;
        _nextPageBtn.IsVisible = totalPages > 1;
        _prevPageBtn.IsEnabled = _pageIndex > 0;
        _nextPageBtn.IsEnabled = endRow < _lastResult.Rows.Count;
        _statusText.Text = totalPages > 1
            ? $"{_lastResult.Rows.Count} rows (page {_pageIndex + 1}/{totalPages}) · {_lastResult.Duration.TotalMilliseconds:F1} ms"
            : $"{_lastResult.Rows.Count} rows · {_lastResult.Duration.TotalMilliseconds:F1} ms";

        var isEditable = _boundTable is not null && _connection?.Profile.ReadOnly != true;

        for (var r = startRow; r < endRow; r++)
        {
            var gridRow = (r - startRow) + 1;
            _gridTable.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var rowValues = _lastResult.Rows[r];
            var keyDict = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            if (isEditable)
            {
                for (var c = 0; c < cols.Count && c < rowValues.Length; c++)
                {
                    if (pkNames.Contains(cols[c].Name))
                    {
                        keyDict[cols[c].Name] = rowValues[c];
                    }
                }
            }

            for (var c = 0; c < cols.Count; c++)
            {
                var colName = cols[c].Name;
                var val = c < rowValues.Length ? rowValues[c] : null;
                var text = val is null ? "NULL" : Convert.ToString(val, CultureInfo.InvariantCulture) ?? string.Empty;

                Control cellContent;
                if (isEditable)
                {
                    var textBox = new TextBox
                    {
                        Text = val is null ? string.Empty : text,
                        Watermark = val is null ? "NULL" : string.Empty,
                        FontSize = 11.5,
                        BorderThickness = new Thickness(0),
                        Padding = new Thickness(6, 3),
                        MinWidth = 90,
                        MaxWidth = 280
                    };
                    textBox.LostFocus += (_, _) =>
                    {
                        if (_boundTable is null || keyDict.Count == 0) return;
                        _pendingMutations.Add(new SqlRowMutation(
                            SqlRowMutationKind.Update,
                            keyDict,
                            new Dictionary<string, object?> { [colName] = textBox.Text }));
                        _applyBtn.IsEnabled = true;
                    };
                    cellContent = textBox;
                }
                else
                {
                    // Lightweight TextBlock for read-only query results avoids freezing UI on wide tables (e.g. sys.columns).
                    var tb = new TextBlock
                    {
                        Text = text,
                        FontSize = 11.5,
                        Padding = new Thickness(8, 4),
                        MaxWidth = 280,
                        TextTrimming = TextTrimming.CharacterEllipsis
                    };
                    if (val is null)
                    {
                        tb.Classes.Add("muted");
                    }

                    cellContent = tb;
                }

                var cell = new Border
                {
                    BorderThickness = new Thickness(0, 0, 1, 1),
                    Child = cellContent
                };
                cell.Bind(Border.BorderBrushProperty, cell.GetResourceObservable("Theme.Border"));
                Grid.SetRow(cell, gridRow);
                Grid.SetColumn(cell, c);
                _gridTable.Children.Add(cell);
            }

            if (isEditable && keyDict.Count > 0)
            {
                var delBtn = new Button { Content = "×", Classes = { "ghost" }, FontSize = 12, MinHeight = 24, Padding = new Thickness(6, 2), VerticalContentAlignment = VerticalAlignment.Center };
                delBtn.Click += (_, _) =>
                {
                    _pendingMutations.Add(new SqlRowMutation(SqlRowMutationKind.Delete, keyDict, null));
                    _applyBtn.IsEnabled = true;
                    _statusText.Text = $"{_pendingMutations.Count} pending change(s).";
                };
                Grid.SetRow(delBtn, gridRow);
                Grid.SetColumn(delBtn, cols.Count);
                _gridTable.Children.Add(delBtn);
            }
        }
    }

    private void AddEmptyRow()
    {
        if (_boundTable is null || _lastResult is null) return;
        var vals = _lastResult.Columns.ToDictionary(c => c.Name, _ => (object?)null, StringComparer.OrdinalIgnoreCase);
        _pendingMutations.Add(new SqlRowMutation(SqlRowMutationKind.Insert, null, vals));
        _applyBtn.IsEnabled = true;
        _statusText.Text = $"{_pendingMutations.Count} pending change(s).";
    }

    private async Task ApplyMutationsAsync()
    {
        if (_connection is null || _boundTable is null || _pendingMutations.Count == 0) return;
        try
        {
            await _connection.ApplyRowChangesAsync(_boundTable.Ref, _pendingMutations);
            var count = _pendingMutations.Count;
            _pendingMutations.Clear();
            _applyBtn.IsEnabled = false;
            _statusText.Text = $"Applied {count} change(s).";
            UpdateTransactionButtons();
        }
        catch (Exception ex)
        {
            _statusText.Text = $"Apply failed: {ex.Message}";
        }
    }

    private async Task CommitAsync()
    {
        if (_connection is null) return;
        await _connection.CommitAsync();
        UpdateTransactionButtons();
        _statusText.Text = "Transaction committed.";
    }

    private async Task RollbackAsync()
    {
        if (_connection is null) return;
        await _connection.RollbackAsync();
        UpdateTransactionButtons();
        _statusText.Text = "Transaction rolled back.";
    }

    private async Task ExportAsync(bool isJson)
    {
        if (_lastResult is null) return;
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null) return;

        var file = await topLevel.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = isJson ? "Export Results to JSON" : "Export Results to CSV",
            SuggestedFileName = isJson ? "query-results.json" : "query-results.csv",
            DefaultExtension = isJson ? "json" : "csv"
        });
        if (file is null) return;

        var path = file.Path.LocalPath;
        if (isJson)
        {
            await SqlExportService.ExportJsonAsync(_lastResult, path);
        }
        else
        {
            await SqlExportService.ExportCsvAsync(_lastResult, path);
        }

        _statusText.Text = $"Exported {_lastResult.Rows.Count} rows to {Path.GetFileName(path)}.";
    }
}
