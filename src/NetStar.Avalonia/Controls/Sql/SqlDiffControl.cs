using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using NetStar.Sdk;

namespace NetStar.Avalonia.Controls.Sql;

/// <summary>
/// Displays Schema Diff or Data Diff results with theme-aware semantic colors
/// (<c>Token.Sql.DiffAdded</c>, <c>Token.Sql.DiffRemoved</c>, <c>Token.Sql.DiffModified</c>)
/// and an action to open the generated migration/sync SQL script.
/// </summary>
public sealed class SqlDiffControl : UserControl
{
    private readonly StackPanel _itemsPanel = new() { Spacing = 4, Margin = new Thickness(10, 8) };
    private readonly TextBlock _summaryText = new() { Classes = { "muted" }, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _openScriptBtn = new() { Content = "Open Migration Script", Classes = { "primary" }, FontSize = 11, Height = 24, Padding = new Thickness(10, 1), IsEnabled = false };
    private string? _lastScript;

    public event EventHandler<string>? OpenScriptRequested;

    public SqlDiffControl()
    {
        _openScriptBtn.Click += (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(_lastScript))
            {
                OpenScriptRequested?.Invoke(this, _lastScript);
            }
        };

        var headerDock = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(_openScriptBtn, Dock.Right);
        headerDock.Children.Add(_openScriptBtn);
        headerDock.Children.Add(_summaryText);

        var header = new Border
        {
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(10, 6),
            Child = headerDock
        };
        header.Bind(Border.BackgroundProperty, header.GetResourceObservable("Theme.Card"));
        header.Bind(Border.BorderBrushProperty, header.GetResourceObservable("Theme.Border"));

        var scroller = new ScrollViewer
        {
            Content = _itemsPanel,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        Grid.SetRow(header, 0);
        Grid.SetRow(scroller, 1);
        root.Children.Add(header);
        root.Children.Add(scroller);
        Content = root;

        _summaryText.Text = "Select two schemas or tables to compare.";
    }

    public void DisplaySchemaDiff(DbSchemaDiffResult diff)
    {
        _itemsPanel.Children.Clear();
        _lastScript = diff.GeneratedMigrationScript;
        _openScriptBtn.IsEnabled = !string.IsNullOrWhiteSpace(_lastScript);
        _summaryText.Text = diff.Items.Count == 0 ? "Schemas are identical." : $"{diff.Items.Count} schema difference(s)";

        foreach (var item in diff.Items)
        {
            var bgKey = item.Kind switch
            {
                SqlDiffKind.Added => "Token.Sql.DiffAdded",
                SqlDiffKind.Removed => "Token.Sql.DiffRemoved",
                _ => "Token.Sql.DiffModified"
            };
            var prefix = item.Kind switch { SqlDiffKind.Added => "+", SqlDiffKind.Removed => "−", _ => "~" };
            var row = new Border
            {
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(8, 5),
                Child = new TextBlock
                {
                    Text = $"{prefix} [{item.ObjectType}] {item.ObjectName} — {item.Description}",
                    FontSize = 11.5,
                    TextWrapping = TextWrapping.Wrap
                }
            };
            row.Bind(Border.BackgroundProperty, row.GetResourceObservable(bgKey));
            _itemsPanel.Children.Add(row);
        }
    }

    public void DisplayDataDiff(DbDataDiffResult diff)
    {
        _itemsPanel.Children.Clear();
        _lastScript = diff.GeneratedSyncScript;
        _openScriptBtn.IsEnabled = !string.IsNullOrWhiteSpace(_lastScript);
        _summaryText.Text = diff.Rows.Count == 0 ? "Table data is identical." : $"{diff.Rows.Count} differing row(s)";

        foreach (var r in diff.Rows)
        {
            var bgKey = r.Kind switch
            {
                SqlDiffKind.Added => "Token.Sql.DiffAdded",
                SqlDiffKind.Removed => "Token.Sql.DiffRemoved",
                _ => "Token.Sql.DiffModified"
            };
            var prefix = r.Kind switch { SqlDiffKind.Added => "+", SqlDiffKind.Removed => "−", _ => "~" };
            var detail = r.Kind == SqlDiffKind.Modified ? $"changed: {string.Join(", ", r.ChangedColumns)}" : r.Kind.ToString();
            var row = new Border
            {
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(8, 5),
                Child = new TextBlock { Text = $"{prefix} Key={r.KeyDisplay}  ({detail})", FontSize = 11.5 }
            };
            row.Bind(Border.BackgroundProperty, row.GetResourceObservable(bgKey));
            _itemsPanel.Children.Add(row);
        }
    }
}
