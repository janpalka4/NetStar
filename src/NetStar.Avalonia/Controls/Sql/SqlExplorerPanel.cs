using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using NetStar.Core.Sql;
using NetStar.Sdk;

namespace NetStar.Avalonia.Controls.Sql;

/// <summary>
/// Dockable SQL Explorer panel showing Connections → Databases → Schemas → Tables, Views, Procedures, and Indexes.
/// Supports search filtering, lazy catalog refresh, and direct entity actions (Data Grid, Designer, ER Diagram, Diff).
/// </summary>
public sealed class SqlExplorerPanel : UserControl
{
    private readonly TextBox _filterBox = new() { Watermark = "Filter tables, views, procedures…", FontSize = 11.5, Height = 26 };
    private readonly StackPanel _treePanel = new() { Spacing = 2, Margin = new Thickness(8, 6) };
    private readonly Dictionary<string, string> _profileStatus = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _profileErrors = new(StringComparer.OrdinalIgnoreCase);
    private DatabaseConnectionService? _service;

    public event EventHandler<DatabaseConnectionProfile>? NewQueryRequested;
    public event EventHandler<(DatabaseConnectionProfile Profile, DbTableDefinition Table)>? OpenTableDataRequested;
    public event EventHandler<(DatabaseConnectionProfile Profile, DbTableDefinition Table)>? DesignTableRequested;
    public event EventHandler<(DatabaseConnectionProfile Profile, DbSchemaNode Schema)>? ShowErDiagramRequested;
    public event EventHandler? OpenDiffRequested;

    public SqlExplorerPanel()
    {
        var addBtn = MakeToolbarButton("+ Connect", "primary", async () => await OpenNewConnectionDialogAsync());
        var refreshBtn = MakeToolbarButton("Refresh", "ghost", async () => await RefreshActiveAsync());
        var erBtn = MakeToolbarButton("ER Diagram", "ghost", () =>
        {
            if (_service?.ActiveConnection is { } conn)
            {
                var cat = _service.GetCachedCatalog(conn.Profile.Id);
                var schema = cat.SelectMany(d => d.Schemas).FirstOrDefault();
                if (schema is not null) ShowErDiagramRequested?.Invoke(this, (conn.Profile, schema));
            }
        });
        var diffBtn = MakeToolbarButton("Diff", "ghost", () => OpenDiffRequested?.Invoke(this, EventArgs.Empty));

        var toolbar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            Margin = new Thickness(8, 6),
            Children = { addBtn, refreshBtn, erBtn, diffBtn }
        };

        _filterBox.Margin = new Thickness(8, 0, 8, 6);
        _filterBox.TextChanged += (_, _) => RebuildTree();

        var topArea = new Border
        {
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = new StackPanel { Children = { toolbar, _filterBox } }
        };
        topArea.Bind(Border.BorderBrushProperty, topArea.GetResourceObservable("Theme.Border"));

        var scroller = new ScrollViewer
        {
            Content = _treePanel,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        Grid.SetRow(topArea, 0);
        Grid.SetRow(scroller, 1);
        root.Children.Add(topArea);
        root.Children.Add(scroller);
        Content = root;
    }

    public void Initialize(DatabaseConnectionService service)
    {
        if (_service is not null)
        {
            _service.ProfilesChanged -= OnChanged;
            _service.ActiveConnectionChanged -= OnConnectionChanged;
        }

        _service = service;
        _service.ProfilesChanged += OnChanged;
        _service.ActiveConnectionChanged += OnConnectionChanged;
        RebuildTree();
    }

    public async Task OpenNewConnectionDialogAsync(DatabaseConnectionProfile? existing = null)
    {
        if (_service is null) return;
        var owner = TopLevel.GetTopLevel(this) as Window;
        var dialog = new SqlConnectionDialog(_service, existing);
        var profile = owner is not null
            ? await dialog.ShowDialog<DatabaseConnectionProfile?>(owner)
            : null;
        if (profile is null) return;

        _service.AddOrUpdateProfile(profile);
        await ConnectWithFeedbackAsync(profile);
    }

    private async Task ConnectWithFeedbackAsync(DatabaseConnectionProfile profile)
    {
        if (_service is null || _profileStatus.ContainsKey(profile.Id)) return;

        _profileErrors.Remove(profile.Id);

        var needsPrompt = DatabaseConnectionService.NeedsPasswordPrompt(profile);
        var owner = TopLevel.GetTopLevel(this) as Window;
        var profileToConnect = profile;
        string? passwordToSave = null;
        string? lastAuthError = null;
        var triedSavedPassword = false;

        while (true)
        {
            if (needsPrompt)
            {
                if (!triedSavedPassword && lastAuthError is null)
                {
                    triedSavedPassword = true;
                    var savedPassword = await _service.SecretStore.GetSecretAsync(profile.Id);
                    if (!string.IsNullOrEmpty(savedPassword))
                    {
                        profileToConnect = profile with
                        {
                            ConnectionString = DatabaseConnectionService.InjectPassword(profile.ConnectionString!, savedPassword)
                        };
                        passwordToSave = null;
                    }
                    else if (owner is not null)
                    {
                        var dialog = new SqlPasswordDialog(profile.Name);
                        var pwdResult = await dialog.ShowDialog<SqlPasswordDialogResult?>(owner);
                        if (pwdResult is null)
                        {
                            return;
                        }

                        passwordToSave = pwdResult.RememberInKeystore && !string.IsNullOrEmpty(pwdResult.Password)
                            ? pwdResult.Password
                            : null;
                        profileToConnect = profile with
                        {
                            ConnectionString = DatabaseConnectionService.InjectPassword(profile.ConnectionString!, pwdResult.Password)
                        };
                    }
                }
                else if (owner is not null)
                {
                    var dialog = new SqlPasswordDialog(profile.Name, lastAuthError);
                    var pwdResult = await dialog.ShowDialog<SqlPasswordDialogResult?>(owner);
                    if (pwdResult is null)
                    {
                        if (lastAuthError is not null)
                        {
                            _profileErrors[profile.Id] = lastAuthError;
                            Dispatcher.UIThread.Post(RebuildTree);
                        }
                        return;
                    }

                    passwordToSave = pwdResult.RememberInKeystore && !string.IsNullOrEmpty(pwdResult.Password)
                        ? pwdResult.Password
                        : null;
                    profileToConnect = profile with
                    {
                        ConnectionString = DatabaseConnectionService.InjectPassword(profile.ConnectionString!, pwdResult.Password)
                    };
                }
            }

            _profileStatus[profile.Id] = "Connecting…";
            RebuildTree();

            try
            {
                await _service.ConnectAsync(profileToConnect);

                // Persist the password only after authentication succeeds so wrong passwords are never stored.
                if (passwordToSave is not null)
                {
                    var saved = await _service.SecretStore.SetSecretAsync(profile.Id, passwordToSave);
                    if (!saved)
                    {
                        _profileErrors[profile.Id] = "Password was not saved: OS keystore is unavailable on this system.";
                    }
                }

                _profileStatus[profile.Id] = "Loading schema…";
                RebuildTree();

                await _service.RefreshCatalogAsync(profile.Id);
                return;
            }
            catch (Exception ex)
            {
                if (needsPrompt && owner is not null && IsAuthenticationFailure(ex))
                {
                    lastAuthError = ex.Message;
                    _profileStatus.Remove(profile.Id);
                    Dispatcher.UIThread.Post(RebuildTree);
                    continue;
                }

                _profileErrors[profile.Id] = ex.Message;
                return;
            }
            finally
            {
                _profileStatus.Remove(profile.Id);
                Dispatcher.UIThread.Post(RebuildTree);
            }
        }
    }

    private static bool IsAuthenticationFailure(Exception ex)
    {
        var msg = ex.ToString();
        return msg.Contains("Login failed", StringComparison.OrdinalIgnoreCase)
               || msg.Contains("password authentication failed", StringComparison.OrdinalIgnoreCase)
               || msg.Contains("Access denied for user", StringComparison.OrdinalIgnoreCase)
               || msg.Contains("authentication failed", StringComparison.OrdinalIgnoreCase)
               || msg.Contains("invalid password", StringComparison.OrdinalIgnoreCase)
               || msg.Contains("ORA-01017", StringComparison.OrdinalIgnoreCase)
               || msg.Contains("28P01", StringComparison.OrdinalIgnoreCase)
               || msg.Contains("SQL30082N", StringComparison.OrdinalIgnoreCase)
               || msg.Contains("Error 18456", StringComparison.OrdinalIgnoreCase);
    }

    private async Task RefreshActiveAsync()
    {
        if (_service?.ActiveConnection is { } conn)
        {
            await _service.RefreshCatalogAsync(conn.Profile.Id);
            RebuildTree();
        }
    }

    private void OnChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(RebuildTree);
    private void OnConnectionChanged(object? sender, IDatabaseConnection? conn) => Dispatcher.UIThread.Post(RebuildTree);

    private void RebuildTree()
    {
        _treePanel.Children.Clear();
        if (_service is null) return;

        var filter = _filterBox.Text?.Trim() ?? string.Empty;
        var profiles = _service.Profiles;
        if (profiles.Count == 0)
        {
            _treePanel.Children.Add(new TextBlock
            {
                Text = "No SQL connections configured. Click \"+ Connect\" to add a database.",
                Classes = { "muted" },
                FontSize = 11.5,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(4, 8)
            });
            return;
        }

        foreach (var profile in profiles)
        {
            var isOpen = _service.GetOpenConnection(profile.Id) is not null;
            var isBusy = _profileStatus.TryGetValue(profile.Id, out var busyText);
            var hasError = _profileErrors.TryGetValue(profile.Id, out var errorText);
            var header = new DockPanel { LastChildFill = true };

            var queryBtn = new Button { Content = "SQL", Classes = { "ghost" }, FontSize = 10.5, Padding = new Thickness(6, 1) };
            queryBtn.Click += (_, _) => NewQueryRequested?.Invoke(this, profile);

            var editBtn = new Button { Content = "Edit", Classes = { "ghost" }, FontSize = 10.5, Padding = new Thickness(6, 1), IsEnabled = !isBusy };
            editBtn.Click += async (_, _) => await OpenNewConnectionDialogAsync(profile);

            var connectBtn = new Button
            {
                Content = isBusy ? busyText : (isOpen ? "Disconnect" : "Connect"),
                Classes = { "ghost" },
                FontSize = 10.5,
                Padding = new Thickness(6, 1),
                IsEnabled = !isBusy
            };
            connectBtn.Click += async (_, _) =>
            {
                if (isOpen)
                {
                    _profileErrors.Remove(profile.Id);
                    await _service.DisconnectAsync(profile.Id);
                    RebuildTree();
                }
                else
                {
                    await ConnectWithFeedbackAsync(profile);
                }
            };

            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Children = { queryBtn, editBtn, connectBtn } };
            DockPanel.SetDock(actions, Dock.Right);
            header.Children.Add(actions);

            var statusGlyph = isBusy ? "◌ " : isOpen ? "● " : hasError ? "▲ " : "○ ";
            var title = new TextBlock
            {
                Text = $"{statusGlyph}{profile.Name} ({profile.Dialect})",
                FontSize = 12,
                FontWeight = FontWeight.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            header.Children.Add(title);

            var cardBody = new StackPanel { Spacing = 2, Children = { header } };
            if (isBusy)
            {
                var busyIndicator = new TextBlock
                {
                    Text = busyText,
                    FontSize = 11,
                    Margin = new Thickness(4, 2)
                };
                busyIndicator.Bind(TextBlock.ForegroundProperty, busyIndicator.GetResourceObservable("Token.Diagnostic.Info"));
                cardBody.Children.Add(busyIndicator);
            }

            if (hasError && !string.IsNullOrWhiteSpace(errorText))
            {
                var errDock = new DockPanel { LastChildFill = true };
                var dismissBtn = new Button { Content = "×", Classes = { "ghost" }, FontSize = 11, Padding = new Thickness(4, 0), VerticalAlignment = VerticalAlignment.Top };
                dismissBtn.Click += (_, _) =>
                {
                    _profileErrors.Remove(profile.Id);
                    RebuildTree();
                };
                DockPanel.SetDock(dismissBtn, Dock.Right);
                errDock.Children.Add(dismissBtn);

                var errText = new TextBlock { Text = errorText, FontSize = 11, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
                errText.Bind(TextBlock.ForegroundProperty, errText.GetResourceObservable("Token.Diagnostic.Error"));
                errDock.Children.Add(errText);

                var errBanner = new Border
                {
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(6, 4),
                    Margin = new Thickness(0, 4, 0, 2),
                    Child = errDock
                };
                errBanner.Bind(Border.BackgroundProperty, errBanner.GetResourceObservable("Token.Debug.ExceptionBackground"));
                cardBody.Children.Add(errBanner);
            }
            if (isOpen)
            {
                var catalog = _service.GetCachedCatalog(profile.Id);
                foreach (var db in catalog)
                {
                    foreach (var schema in db.Schemas)
                    {
                        var tables = schema.Tables
                            .Where(t => filter.Length == 0 || t.Ref.Name.Contains(filter, StringComparison.OrdinalIgnoreCase))
                            .ToList();
                        if (tables.Count > 0)
                        {
                            cardBody.Children.Add(CreateSectionHeader($"Tables ({tables.Count})", "Token.Sql.NodeTable"));
                            foreach (var tbl in tables)
                            {
                                cardBody.Children.Add(CreateTableRow(profile, tbl));
                            }
                        }

                        var views = schema.Views
                            .Where(v => filter.Length == 0 || v.Name.Contains(filter, StringComparison.OrdinalIgnoreCase))
                            .ToList();
                        if (views.Count > 0)
                        {
                            cardBody.Children.Add(CreateSectionHeader($"Views ({views.Count})", "Token.Sql.NodeView"));
                            foreach (var v in views)
                            {
                                cardBody.Children.Add(new TextBlock { Text = $"  {v.Name}", FontSize = 11.5, Margin = new Thickness(12, 1) });
                            }
                        }

                        var procs = schema.Procedures
                            .Where(p => filter.Length == 0 || p.Name.Contains(filter, StringComparison.OrdinalIgnoreCase))
                            .ToList();
                        if (procs.Count > 0)
                        {
                            cardBody.Children.Add(CreateSectionHeader($"Procedures ({procs.Count})", "Token.Sql.NodeProcedure"));
                            foreach (var p in procs)
                            {
                                cardBody.Children.Add(new TextBlock { Text = $"  {p.Name}", FontSize = 11.5, Margin = new Thickness(12, 1) });
                            }
                        }
                    }
                }
            }

            var border = new Border
            {
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(8, 6),
                Margin = new Thickness(0, 0, 0, 4),
                Child = cardBody
            };
            border.Bind(Border.BackgroundProperty, border.GetResourceObservable("Theme.Card"));
            border.Bind(Border.BorderBrushProperty, border.GetResourceObservable("Theme.Border"));
            _treePanel.Children.Add(border);
        }
    }

    private Control CreateTableRow(DatabaseConnectionProfile profile, DbTableDefinition tbl)
    {
        var row = new DockPanel { LastChildFill = true, Margin = new Thickness(8, 1) };
        var designBtn = new Button { Content = "Design", Classes = { "ghost" }, FontSize = 10.5, Padding = new Thickness(5, 1) };
        designBtn.Click += (_, _) => DesignTableRequested?.Invoke(this, (profile, tbl));
        DockPanel.SetDock(designBtn, Dock.Right);
        row.Children.Add(designBtn);

        var openBtn = new Button
        {
            Content = tbl.Ref.Name,
            Classes = { "ghost" },
            HorizontalAlignment = HorizontalAlignment.Left,
            FontSize = 11.5,
            Padding = new Thickness(6, 1)
        };
        openBtn.Click += (_, _) => OpenTableDataRequested?.Invoke(this, (profile, tbl));
        row.Children.Add(openBtn);
        return row;
    }

    private static TextBlock CreateSectionHeader(string text, string colorKey)
    {
        var tb = new TextBlock
        {
            Text = text,
            FontSize = 10.5,
            FontWeight = FontWeight.SemiBold,
            Margin = new Thickness(4, 4, 0, 1)
        };
        tb.Bind(TextBlock.ForegroundProperty, tb.GetResourceObservable(colorKey));
        return tb;
    }

    private void ShowError(string message)
    {
        var tb = new TextBlock { Text = message, FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4) };
        tb.Bind(TextBlock.ForegroundProperty, tb.GetResourceObservable("Token.Diagnostic.Error"));
        _treePanel.Children.Insert(0, tb);
    }

    private static Button MakeToolbarButton(string label, string cls, Action onClick)
    {
        var btn = new Button
        {
            Content = label,
            Classes = { cls },
            FontSize = 11,
            Height = 24,
            Padding = new Thickness(8, 2),
            VerticalContentAlignment = VerticalAlignment.Center
        };
        btn.Click += (_, _) => onClick();
        return btn;
    }
}
