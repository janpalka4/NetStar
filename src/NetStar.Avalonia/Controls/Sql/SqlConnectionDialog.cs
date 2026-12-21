using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using NetStar.Core.Sql;
using NetStar.Sdk;

namespace NetStar.Avalonia.Controls.Sql;

/// <summary>
/// Shadcn-themed modal dialog for creating or editing a SQL connection profile
/// (Remote Server or Local File, dialect selection with live driver availability,
/// Auto-commit / Safe Mode / Read-Only, and Test Connection).
/// </summary>
public sealed class SqlConnectionDialog : Window
{
    private readonly DatabaseConnectionService _service;
    private readonly TextBox _nameBox = new() { Watermark = "e.g. Local App DB", FontSize = 12 };
    private readonly ComboBox _dialectBox = new() { Classes = { "shadcn" }, HorizontalAlignment = HorizontalAlignment.Stretch, MaxDropDownHeight = 220 };
    private readonly TextBlock _driverStatusText = new() { FontSize = 11, TextWrapping = TextWrapping.Wrap };
    private readonly RadioButton _remoteRadio = new() { Content = "Remote Server", IsChecked = true, FontSize = 12 };
    private readonly RadioButton _localRadio = new() { Content = "Local File", FontSize = 12 };
    private readonly TextBox _connStrBox = new() { Watermark = "Host=localhost;Database=app;Username=postgres;Password=${ENV:DB_PASSWORD}", FontSize = 12 };
    private readonly TextBox _filePathBox = new() { Watermark = "/path/to/database.db (or :memory:)", FontSize = 12 };
    private readonly StackPanel _remotePanel = new() { Spacing = 4 };
    private readonly StackPanel _localPanel = new() { Spacing = 4, IsVisible = false };
    private readonly CheckBox _autoCommitCheck = new() { Content = "Auto-commit transactions", IsChecked = true, FontSize = 12 };
    private readonly CheckBox _safeModeCheck = new() { Content = "Safe Mode (warn on UPDATE/DELETE without WHERE)", IsChecked = true, FontSize = 12 };
    private readonly CheckBox _readOnlyCheck = new() { Content = "Read-only connection", IsChecked = false, FontSize = 12 };
    private readonly TextBlock _statusText = new() { FontSize = 11.5, TextWrapping = TextWrapping.Wrap };
    private readonly string _profileId;

    public DatabaseConnectionProfile? ResultProfile { get; private set; }

    public SqlConnectionDialog(DatabaseConnectionService service, DatabaseConnectionProfile? existing = null)
    {
        _service = service;
        _profileId = existing?.Id ?? Guid.NewGuid().ToString("N");

        Title = existing is null ? "New SQL Connection" : "Edit SQL Connection";
        Width = 520;
        Height = 510;
        MinWidth = 460;
        MinHeight = 440;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        this.Bind(BackgroundProperty, this.GetResourceObservable("Theme.Background"));

        var dialects = Enum.GetValues<SqlDialectId>().ToList();
        _dialectBox.ItemsSource = dialects;
        _dialectBox.SelectedItem = existing?.Dialect ?? SqlDialectId.Sqlite;
        _dialectBox.SelectionChanged += (_, _) => UpdateDialectInfo();

        if (existing is not null)
        {
            _nameBox.Text = existing.Name;
            _connStrBox.Text = existing.ConnectionString ?? string.Empty;
            _filePathBox.Text = existing.FilePath ?? string.Empty;
            _localRadio.IsChecked = existing.Mode == DatabaseConnectionMode.LocalFile;
            _remoteRadio.IsChecked = existing.Mode == DatabaseConnectionMode.Remote;
            _autoCommitCheck.IsChecked = existing.AutoCommit;
            _safeModeCheck.IsChecked = existing.SafeModeEnabled;
            _readOnlyCheck.IsChecked = existing.ReadOnly;
        }
        else
        {
            _localRadio.IsChecked = true;
            _remoteRadio.IsChecked = false;
        }

        _remoteRadio.IsCheckedChanged += (_, _) => UpdateModeVisibility();
        _localRadio.IsCheckedChanged += (_, _) => UpdateModeVisibility();

        var browseBtn = new Button { Content = "Browse…", Classes = { "secondary" }, Padding = new Thickness(10, 4), FontSize = 11.5 };
        browseBtn.Click += async (_, _) => await BrowseFileAsync();

        var fileGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        Grid.SetColumn(_filePathBox, 0);
        Grid.SetColumn(browseBtn, 1);
        browseBtn.Margin = new Thickness(6, 0, 0, 0);
        fileGrid.Children.Add(_filePathBox);
        fileGrid.Children.Add(browseBtn);

        _remotePanel.Children.Add(CreateLabel("CONNECTION STRING (USE ${ENV:VAR} FOR SECRETS)"));
        _remotePanel.Children.Add(_connStrBox);

        _localPanel.Children.Add(CreateLabel("DATABASE FILE PATH"));
        _localPanel.Children.Add(fileGrid);

        var testBtn = new Button { Content = "Test Connection", Classes = { "secondary" }, FontSize = 12, Padding = new Thickness(12, 6) };
        testBtn.Click += async (_, _) => await TestConnectionAsync();

        var cancelBtn = new Button { Content = "Cancel", Classes = { "ghost" }, FontSize = 12, Padding = new Thickness(12, 6) };
        cancelBtn.Click += (_, _) => Close();

        var saveBtn = new Button { Content = "Save & Connect", Classes = { "primary" }, FontSize = 12, Padding = new Thickness(14, 6) };
        saveBtn.Click += (_, _) =>
        {
            ResultProfile = BuildProfile();
            Close(ResultProfile);
        };

        var form = new StackPanel
        {
            Spacing = 10,
            Children =
            {
                CreateLabel("CONNECTION NAME"),
                _nameBox,
                CreateLabel("SQL DIALECT"),
                _dialectBox,
                _driverStatusText,
                CreateLabel("CONNECTION MODE"),
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14, Children = { _remoteRadio, _localRadio } },
                _remotePanel,
                _localPanel,
                new Border { Height = 1 },
                _autoCommitCheck,
                _safeModeCheck,
                _readOnlyCheck,
                _statusText
            }
        };

        var footer = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 14, 0, 0) };
        DockPanel.SetDock(testBtn, Dock.Left);
        var rightBtns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { cancelBtn, saveBtn } };
        DockPanel.SetDock(rightBtns, Dock.Right);
        footer.Children.Add(testBtn);
        footer.Children.Add(rightBtns);

        var root = new Grid { RowDefinitions = new RowDefinitions("*,Auto") };
        var scroller = new ScrollViewer { Content = form };
        Grid.SetRow(scroller, 0);
        Grid.SetRow(footer, 1);
        root.Children.Add(scroller);
        root.Children.Add(footer);

        var card = new Border { Classes = { "card" }, Margin = new Thickness(16), Padding = new Thickness(20), Child = root };
        Content = card;

        UpdateDialectInfo();
        UpdateModeVisibility();
    }

    private void UpdateDialectInfo()
    {
        var dialect = _dialectBox.SelectedItem is SqlDialectId d ? d : SqlDialectId.Sqlite;
        var provider = _service.GetProvider(dialect);
        if (provider is null)
        {
            _driverStatusText.Text = "No provider registered for this dialect.";
            _driverStatusText.Bind(TextBlock.ForegroundProperty, _driverStatusText.GetResourceObservable("Token.Diagnostic.Error"));
        }
        else if (provider.IsDriverAvailable)
        {
            _driverStatusText.Text = $"Driver ready ({provider.DisplayName}).";
            _driverStatusText.Bind(TextBlock.ForegroundProperty, _driverStatusText.GetResourceObservable("Token.Syntax.String"));
        }
        else
        {
            _driverStatusText.Text = provider.DriverHint ?? "Optional driver is not installed.";
            _driverStatusText.Bind(TextBlock.ForegroundProperty, _driverStatusText.GetResourceObservable("Token.Diagnostic.Warning"));
        }

        if (provider is { SupportsLocalFile: true } && dialect == SqlDialectId.Sqlite)
        {
            _localRadio.IsChecked = true;
        }
    }

    private void UpdateModeVisibility()
    {
        var isLocal = _localRadio.IsChecked == true;
        _localPanel.IsVisible = isLocal;
        _remotePanel.IsVisible = !isLocal;
    }

    private async Task BrowseFileAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Select Database File",
            AllowMultiple = false
        });
        if (files.Count > 0)
        {
            _filePathBox.Text = files[0].Path.LocalPath;
        }
    }

    private async Task TestConnectionAsync()
    {
        var profile = BuildProfile();
        _statusText.Text = "Testing connection…";
        _statusText.Bind(TextBlock.ForegroundProperty, _statusText.GetResourceObservable("Theme.MutedForeground"));

        var result = await _service.TestConnectionAsync(profile);
        _statusText.Text = $"{result.Message} ({result.Duration.TotalMilliseconds:F0} ms)";
        _statusText.Bind(TextBlock.ForegroundProperty, _statusText.GetResourceObservable(
            result.Success ? "Token.Syntax.String" : "Token.Diagnostic.Error"));
    }

    private DatabaseConnectionProfile BuildProfile()
    {
        var dialect = _dialectBox.SelectedItem is SqlDialectId d ? d : SqlDialectId.Sqlite;
        var mode = _localRadio.IsChecked == true ? DatabaseConnectionMode.LocalFile : DatabaseConnectionMode.Remote;
        var name = string.IsNullOrWhiteSpace(_nameBox.Text) ? $"{dialect} Connection" : _nameBox.Text.Trim();
        return new DatabaseConnectionProfile
        {
            Id = _profileId,
            Name = name,
            Dialect = dialect,
            Mode = mode,
            ConnectionString = _connStrBox.Text?.Trim(),
            FilePath = _filePathBox.Text?.Trim(),
            AutoCommit = _autoCommitCheck.IsChecked == true,
            SafeModeEnabled = _safeModeCheck.IsChecked == true,
            ReadOnly = _readOnlyCheck.IsChecked == true
        };
    }

    private static TextBlock CreateLabel(string text) => new()
    {
        Text = text,
        Classes = { "muted" },
        FontSize = 10.5,
        FontWeight = FontWeight.SemiBold
    };
}
