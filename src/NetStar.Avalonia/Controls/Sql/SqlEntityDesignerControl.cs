using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using NetStar.Core.Sql;
using NetStar.Sdk;

namespace NetStar.Avalonia.Controls.Sql;

/// <summary>
/// Visual table/entity designer allowing inspection and editing of columns, PK/auto-increment,
/// foreign keys, indexes, and live DDL preview for the selected SQL dialect.
/// </summary>
public sealed class SqlEntityDesignerControl : UserControl
{
    private readonly TextBox _tableNameBox = new() { FontSize = 12, Width = 220 };
    private readonly StackPanel _columnsPanel = new() { Spacing = 4 };
    private readonly StackPanel _fkPanel = new() { Spacing = 4 };
    private readonly StackPanel _indexPanel = new() { Spacing = 4 };
    private readonly TextBox _ddlPreview = new()
    {
        IsReadOnly = true,
        AcceptsReturn = true,
        FontFamily = new FontFamily("JetBrains Mono, Cascadia Code, Fira Code, monospace"),
        FontSize = 12,
        MinHeight = 140
    };

    private SqlDialectId _dialect = SqlDialectId.PostgreSql;
    private readonly List<DbColumnDefinition> _columns = [];
    private readonly List<DbForeignKeyDefinition> _foreignKeys = [];
    private readonly List<DbIndexDefinition> _indexes = [];

    public event EventHandler<string>? OpenDdlInEditorRequested;

    public SqlEntityDesignerControl()
    {
        var addColBtn = new Button { Content = "+ Column", Classes = { "secondary" }, FontSize = 11.5, Padding = new Thickness(8, 3) };
        addColBtn.Click += (_, _) =>
        {
            _columns.Add(new DbColumnDefinition($"col_{_columns.Count + 1}", "TEXT", true));
            RebuildColumns();
            RefreshDdl();
        };

        var openDdlBtn = new Button { Content = "Open DDL in Editor", Classes = { "primary" }, FontSize = 11.5, Padding = new Thickness(10, 3) };
        openDdlBtn.Click += (_, _) => OpenDdlInEditorRequested?.Invoke(this, _ddlPreview.Text ?? string.Empty);

        var header = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Margin = new Thickness(10, 8),
            Children =
            {
                new TextBlock { Text = "Table:", Classes = { "muted" }, VerticalAlignment = VerticalAlignment.Center, FontSize = 12 },
                _tableNameBox,
                addColBtn,
                openDdlBtn
            }
        };
        _tableNameBox.TextChanged += (_, _) => RefreshDdl();

        var tabs = new TabControl
        {
            Items =
            {
                new TabItem { Header = "Columns", Content = new ScrollViewer { Content = _columnsPanel, Padding = new Thickness(10) } },
                new TabItem { Header = "Foreign Keys", Content = new ScrollViewer { Content = _fkPanel, Padding = new Thickness(10) } },
                new TabItem { Header = "Indexes", Content = new ScrollViewer { Content = _indexPanel, Padding = new Thickness(10) } },
                new TabItem { Header = "DDL Preview", Content = _ddlPreview }
            }
        };

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        var topBorder = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Child = header };
        topBorder.Bind(Border.BorderBrushProperty, topBorder.GetResourceObservable("Theme.Border"));
        Grid.SetRow(topBorder, 0);
        Grid.SetRow(tabs, 1);
        root.Children.Add(topBorder);
        root.Children.Add(tabs);
        Content = root;
    }

    public void LoadTable(DbTableDefinition table, SqlDialectId dialect)
    {
        _dialect = dialect;
        _tableNameBox.Text = table.Ref.Name;
        _columns.Clear();
        _columns.AddRange(table.Columns);
        _foreignKeys.Clear();
        _foreignKeys.AddRange(table.ForeignKeys);
        _indexes.Clear();
        _indexes.AddRange(table.Indexes);

        RebuildColumns();
        RebuildForeignKeys();
        RebuildIndexes();
        RefreshDdl();
    }

    private void RebuildColumns()
    {
        _columnsPanel.Children.Clear();
        for (var i = 0; i < _columns.Count; i++)
        {
            var idx = i;
            var col = _columns[idx];
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("180,150,Auto,Auto,Auto,Auto") };

            var nameBox = new TextBox { Text = col.Name, FontSize = 11.5, Margin = new Thickness(0, 0, 6, 0) };
            var typeBox = new TextBox { Text = col.DataType, FontSize = 11.5, Margin = new Thickness(0, 0, 6, 0) };
            var pkCheck = new CheckBox { Content = "PK", IsChecked = col.IsPrimaryKey, FontSize = 11, Margin = new Thickness(0, 0, 8, 0) };
            var nullCheck = new CheckBox { Content = "NULL", IsChecked = col.IsNullable, FontSize = 11, Margin = new Thickness(0, 0, 8, 0) };
            var aiCheck = new CheckBox { Content = "AI", IsChecked = col.IsAutoIncrement, FontSize = 11, Margin = new Thickness(0, 0, 8, 0) };
            var delBtn = new Button { Content = "×", Classes = { "ghost" }, Padding = new Thickness(6, 0) };

            nameBox.TextChanged += (_, _) => { _columns[idx] = _columns[idx] with { Name = nameBox.Text ?? string.Empty }; RefreshDdl(); };
            typeBox.TextChanged += (_, _) => { _columns[idx] = _columns[idx] with { DataType = typeBox.Text ?? "TEXT" }; RefreshDdl(); };
            pkCheck.IsCheckedChanged += (_, _) => { _columns[idx] = _columns[idx] with { IsPrimaryKey = pkCheck.IsChecked == true }; RefreshDdl(); };
            nullCheck.IsCheckedChanged += (_, _) => { _columns[idx] = _columns[idx] with { IsNullable = nullCheck.IsChecked == true }; RefreshDdl(); };
            aiCheck.IsCheckedChanged += (_, _) => { _columns[idx] = _columns[idx] with { IsAutoIncrement = aiCheck.IsChecked == true }; RefreshDdl(); };
            delBtn.Click += (_, _) => { _columns.RemoveAt(idx); RebuildColumns(); RefreshDdl(); };

            Grid.SetColumn(nameBox, 0);
            Grid.SetColumn(typeBox, 1);
            Grid.SetColumn(pkCheck, 2);
            Grid.SetColumn(nullCheck, 3);
            Grid.SetColumn(aiCheck, 4);
            Grid.SetColumn(delBtn, 5);
            row.Children.Add(nameBox);
            row.Children.Add(typeBox);
            row.Children.Add(pkCheck);
            row.Children.Add(nullCheck);
            row.Children.Add(aiCheck);
            row.Children.Add(delBtn);
            _columnsPanel.Children.Add(row);
        }
    }

    private void RebuildForeignKeys()
    {
        _fkPanel.Children.Clear();
        if (_foreignKeys.Count == 0)
        {
            _fkPanel.Children.Add(new TextBlock { Text = "No foreign keys defined.", Classes = { "muted" }, FontSize = 11.5 });
            return;
        }

        foreach (var fk in _foreignKeys)
        {
            _fkPanel.Children.Add(new TextBlock
            {
                Text = $"{fk.Name}: {fk.SourceColumn} → {fk.TargetTable}.{fk.TargetColumn}",
                FontSize = 11.5
            });
        }
    }

    private void RebuildIndexes()
    {
        _indexPanel.Children.Clear();
        if (_indexes.Count == 0)
        {
            _indexPanel.Children.Add(new TextBlock { Text = "No indexes defined.", Classes = { "muted" }, FontSize = 11.5 });
            return;
        }

        foreach (var ix in _indexes)
        {
            var tag = ix.IsPrimary ? " [PK]" : ix.IsUnique ? " [UNIQUE]" : string.Empty;
            _indexPanel.Children.Add(new TextBlock
            {
                Text = $"{ix.Name}{tag}: ({string.Join(", ", ix.Columns)})",
                FontSize = 11.5
            });
        }
    }

    private void RefreshDdl()
    {
        var tableName = string.IsNullOrWhiteSpace(_tableNameBox.Text) ? "new_table" : _tableNameBox.Text.Trim();
        var sb = new StringBuilder();
        sb.AppendLine($"CREATE TABLE {SqlDiffEngine.QuoteIdentifier(tableName, _dialect)} (");
        for (var i = 0; i < _columns.Count; i++)
        {
            var c = _columns[i];
            var pk = c.IsPrimaryKey ? " PRIMARY KEY" : "";
            var nn = !c.IsNullable && !c.IsPrimaryKey ? " NOT NULL" : "";
            var ai = c.IsAutoIncrement ? (_dialect == SqlDialectId.MySql ? " AUTO_INCREMENT" : _dialect == SqlDialectId.Sqlite ? " AUTOINCREMENT" : "") : "";
            var comma = i < _columns.Count - 1 || _foreignKeys.Count > 0 ? "," : "";
            sb.AppendLine($"    {SqlDiffEngine.QuoteIdentifier(c.Name, _dialect)} {c.DataType}{pk}{ai}{nn}{comma}");
        }

        for (var i = 0; i < _foreignKeys.Count; i++)
        {
            var fk = _foreignKeys[i];
            var comma = i < _foreignKeys.Count - 1 ? "," : "";
            sb.AppendLine($"    FOREIGN KEY ({SqlDiffEngine.QuoteIdentifier(fk.SourceColumn, _dialect)}) REFERENCES {SqlDiffEngine.QuoteIdentifier(fk.TargetTable, _dialect)}({SqlDiffEngine.QuoteIdentifier(fk.TargetColumn, _dialect)}){comma}");
        }

        sb.Append(");");
        _ddlPreview.Text = sb.ToString();
    }
}
