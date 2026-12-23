using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using NetStar.Core.Workspace;

namespace NetStar.Avalonia.Controls;

/// <summary>
/// shadcn-styled NuGet Package Manager panel backed by <see cref="NuGetCliService"/>.
/// </summary>
public sealed class NuGetManagerPanel : UserControl
{
    private sealed record ProjectOption(string DisplayName, string FullPath)
    {
        public override string ToString() => DisplayName;
    }

    private readonly NuGetCliService _service = new();
    private readonly ComboBox _projectBox = new() { MinWidth = 190, MinHeight = 32, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBox _searchBox = new() { Classes = { "shadcn" }, Watermark = "Search NuGet.org...", Width = 220, MinHeight = 32, VerticalAlignment = VerticalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center };
    private readonly TextBox _pkgIdBox = new() { Classes = { "shadcn" }, Watermark = "Package ID", Width = 180, MinHeight = 32, VerticalAlignment = VerticalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center };
    private readonly TextBox _pkgVerBox = new() { Classes = { "shadcn" }, Watermark = "Version (opt.)", Width = 120, MinHeight = 32, VerticalAlignment = VerticalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center };
    private readonly StackPanel _searchSection = new() { Spacing = 6, IsVisible = false };
    private readonly StackPanel _searchResultsList = new() { Spacing = 5 };
    private readonly StackPanel _installedSection = new() { Spacing = 6 };
    private readonly StackPanel _packagesList = new() { Spacing = 5 };
    private readonly TextBlock _statusText = new() { FontSize = 11.5, Classes = { "muted" }, Text = "Open a solution to manage NuGet packages." };

    public NuGetManagerPanel()
    {
        var refreshBtn = CreateButton("Refresh", "secondary");
        refreshBtn.Click += async (_, _) => await RefreshPackagesAsync();

        var searchBtn = CreateButton("Search", "secondary");
        searchBtn.Click += async (_, _) => await SearchNuGetAsync();
        _searchBox.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                await SearchNuGetAsync();
            }
            else if (e.Key == Key.Escape)
            {
                ClearSearchResults();
                e.Handled = true;
            }
        };

        var clearSearchBtn = CreateButton("Clear", "ghost");
        clearSearchBtn.FontSize = 11;
        clearSearchBtn.Padding = new Thickness(8, 2);
        clearSearchBtn.Click += (_, _) => ClearSearchResults();

        var addBtn = CreateButton("Install", "primary");
        addBtn.Click += async (_, _) => await InstallPackageAsync();

        _projectBox.SelectionChanged += async (_, _) => await RefreshPackagesAsync();

        var divider1 = CreateVerticalDivider();
        var divider2 = CreateVerticalDivider();

        var toolbar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _projectBox, refreshBtn, divider1, _searchBox, searchBtn, divider2, _pkgIdBox, _pkgVerBox, addBtn }
        };

        var header = new Border
        {
            Padding = new Thickness(12, 8),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = new ScrollViewer
            {
                HorizontalScrollBarVisibility = global::Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = global::Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
                Content = toolbar
            }
        };
        header.Bind(Border.BorderBrushProperty, header.GetResourceObservable("Theme.Border"));

        // Search results header with Clear action.
        var searchHeader = new Grid { ColumnDefinitions = ColumnDefinitions.Parse("*,Auto") };
        var searchTitle = CreateSectionTitle("SEARCH RESULTS");
        Grid.SetColumn(searchTitle, 0);
        Grid.SetColumn(clearSearchBtn, 1);
        searchHeader.Children.Add(searchTitle);
        searchHeader.Children.Add(clearSearchBtn);
        _searchSection.Children.Add(searchHeader);
        _searchSection.Children.Add(_searchResultsList);

        // Installed packages section header.
        _installedSection.Children.Add(CreateSectionTitle("INSTALLED PACKAGES"));
        _installedSection.Children.Add(_packagesList);

        var contentStack = new StackPanel
        {
            Spacing = 14,
            Children = { _searchSection, _installedSection }
        };

        var scroll = new ScrollViewer
        {
            Padding = new Thickness(12, 10),
            Content = contentStack
        };

        var footer = new Border
        {
            Padding = new Thickness(12, 6),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Child = _statusText
        };
        footer.Bind(Border.BorderBrushProperty, footer.GetResourceObservable("Theme.Border"));

        var root = new Grid { RowDefinitions = RowDefinitions.Parse("Auto,*,Auto") };
        Grid.SetRow(header, 0);
        Grid.SetRow(scroll, 1);
        Grid.SetRow(footer, 2);
        root.Children.Add(header);
        root.Children.Add(scroll);
        root.Children.Add(footer);
        Content = root;
    }

    public void SetSolutionRoot(string? root)
    {
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
        {
            _projectBox.ItemsSource = Array.Empty<ProjectOption>();
            _packagesList.Children.Clear();
            ClearSearchResults();
            _statusText.Text = "Open a solution to manage NuGet packages.";
            return;
        }

        var projects = Directory.EnumerateFiles(root, "*.csproj", SearchOption.AllDirectories)
            .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase) &&
                        !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .Select(p => new ProjectOption(Path.GetFileName(p), p))
            .ToList();

        _projectBox.ItemsSource = projects;
        if (projects.Count > 0)
        {
            _projectBox.SelectedIndex = 0;
        }
        else
        {
            _packagesList.Children.Clear();
            _statusText.Text = "No .csproj files found in workspace.";
        }
    }

    private void ClearSearchResults()
    {
        _searchResultsList.Children.Clear();
        _searchSection.IsVisible = false;
    }

    private string? GetSelectedProjectPath() =>
        (_projectBox.SelectedItem as ProjectOption)?.FullPath;

    private async Task RefreshPackagesAsync()
    {
        var projPath = GetSelectedProjectPath();
        if (projPath is null || !File.Exists(projPath))
        {
            return;
        }

        _statusText.Text = $"Loading packages for {Path.GetFileName(projPath)}...";
        _packagesList.Children.Clear();

        var packages = await _service.ListPackagesAsync(projPath);
        Dispatcher.UIThread.Post(() =>
        {
            _packagesList.Children.Clear();
            if (packages.Count == 0)
            {
                _packagesList.Children.Add(new TextBlock
                {
                    Text = "No NuGet packages installed in this project.",
                    FontSize = 12,
                    Classes = { "muted" },
                    Margin = new Thickness(4, 2)
                });
            }
            else
            {
                foreach (var pkg in packages)
                {
                    var removeBtn = CreateButton("Remove", "destructive");
                    removeBtn.FontSize = 11;
                    removeBtn.Padding = new Thickness(10, 4);
                    removeBtn.MinHeight = 26;
                    var pkgId = pkg.Id;
                    removeBtn.Click += async (_, _) =>
                    {
                        _statusText.Text = $"Removing {pkgId}...";
                        var ok = await _service.RemovePackageAsync(projPath, pkgId);
                        _statusText.Text = ok ? $"Removed {pkgId}." : $"Failed to remove {pkgId}.";
                        await RefreshPackagesAsync();
                    };

                    var row = new Grid { ColumnDefinitions = ColumnDefinitions.Parse("*,Auto,Auto") };
                    var idText = new TextBlock
                    {
                        Text = pkg.Id,
                        FontSize = 12.5,
                        FontWeight = FontWeight.Medium,
                        VerticalAlignment = VerticalAlignment.Center,
                        TextTrimming = TextTrimming.CharacterEllipsis
                    };
                    var verBadge = CreateVersionBadge(pkg.ResolvedVersion);
                    verBadge.Margin = new Thickness(0, 0, 10, 0);

                    Grid.SetColumn(idText, 0);
                    Grid.SetColumn(verBadge, 1);
                    Grid.SetColumn(removeBtn, 2);
                    row.Children.Add(idText);
                    row.Children.Add(verBadge);
                    row.Children.Add(removeBtn);

                    _packagesList.Children.Add(CreateRowCard(row));
                }
            }

            _statusText.Text = packages.Count == 0
                ? $"No NuGet packages in {Path.GetFileName(projPath)}."
                : $"{packages.Count} package(s) in {Path.GetFileName(projPath)}.";
        });
    }

    private async Task SearchNuGetAsync()
    {
        var query = _searchBox.Text?.Trim();
        if (string.IsNullOrWhiteSpace(query))
        {
            ClearSearchResults();
            return;
        }

        _statusText.Text = $"Searching NuGet.org for '{query}'...";
        var results = await _service.SearchPackagesAsync(query);
        Dispatcher.UIThread.Post(() =>
        {
            _searchResultsList.Children.Clear();
            if (results.Count == 0)
            {
                _searchSection.IsVisible = false;
                _statusText.Text = $"No search results for '{query}' (offline or no match).";
                return;
            }

            foreach (var (id, ver, desc) in results)
            {
                var installBtn = CreateButton("Install", "primary");
                installBtn.FontSize = 11;
                installBtn.Padding = new Thickness(12, 4);
                installBtn.MinHeight = 26;
                var pkgId = id;
                var pkgVer = ver;
                installBtn.Click += async (_, _) =>
                {
                    _pkgIdBox.Text = pkgId;
                    _pkgVerBox.Text = pkgVer;
                    await InstallPackageAsync();
                };

                var titleRow = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 8,
                    VerticalAlignment = VerticalAlignment.Center,
                    Children =
                    {
                        new TextBlock
                        {
                            Text = id,
                            FontSize = 12.5,
                            FontWeight = FontWeight.SemiBold,
                            VerticalAlignment = VerticalAlignment.Center
                        },
                        CreateVersionBadge(ver)
                    }
                };

                var info = new StackPanel { Spacing = 3, Margin = new Thickness(0, 0, 12, 0) };
                info.Children.Add(titleRow);

                var cleanDesc = CleanDescription(desc);
                if (!string.IsNullOrWhiteSpace(cleanDesc))
                {
                    info.Children.Add(new TextBlock
                    {
                        Text = cleanDesc,
                        FontSize = 11.5,
                        Classes = { "muted" },
                        MaxLines = 1,
                        TextTrimming = TextTrimming.CharacterEllipsis
                    });
                }

                var row = new Grid { ColumnDefinitions = ColumnDefinitions.Parse("*,Auto") };
                Grid.SetColumn(info, 0);
                Grid.SetColumn(installBtn, 1);
                row.Children.Add(info);
                row.Children.Add(installBtn);

                _searchResultsList.Children.Add(CreateRowCard(row));
            }

            _searchSection.IsVisible = true;
            _statusText.Text = $"Found {results.Count} package(s) on NuGet.org.";
        });
    }

    private async Task InstallPackageAsync()
    {
        var projPath = GetSelectedProjectPath();
        if (projPath is null)
        {
            _statusText.Text = "Select a project (.csproj) first.";
            return;
        }

        var id = _pkgIdBox.Text?.Trim();
        if (string.IsNullOrWhiteSpace(id))
        {
            _statusText.Text = "Enter a package ID first.";
            return;
        }

        var ver = _pkgVerBox.Text?.Trim();
        _statusText.Text = $"Installing {id}...";
        var ok = await _service.AddPackageAsync(projPath, id, string.IsNullOrWhiteSpace(ver) ? null : ver);
        _statusText.Text = ok ? $"Installed {id}." : $"Failed to install {id}.";
        if (ok)
        {
            _pkgIdBox.Text = string.Empty;
            _pkgVerBox.Text = string.Empty;
            await RefreshPackagesAsync();
        }
    }

    private static string CleanDescription(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        var marker = raw.IndexOf("Commonly used types:", StringComparison.OrdinalIgnoreCase);
        var trimmed = marker >= 0 ? raw[..marker] : raw;

        var builtMarker = trimmed.IndexOf("This package was built from", StringComparison.OrdinalIgnoreCase);
        if (builtMarker >= 0)
        {
            trimmed = trimmed[..builtMarker];
        }

        return string.Join(' ', trimmed.Split(['\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries)).Trim();
    }

    private static Button CreateButton(string content, string styleClass) => new()
    {
        Classes = { styleClass },
        Content = content,
        MinHeight = 32,
        Padding = new Thickness(12, 6),
        VerticalAlignment = VerticalAlignment.Center,
        VerticalContentAlignment = VerticalAlignment.Center,
        HorizontalContentAlignment = HorizontalAlignment.Center
    };

    private static TextBlock CreateSectionTitle(string text) => new()
    {
        Text = text,
        FontSize = 10.5,
        FontWeight = FontWeight.SemiBold,
        Classes = { "muted" },
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(2, 0, 0, 0)
    };

    private static Border CreateVerticalDivider()
    {
        var border = new Border
        {
            Width = 1,
            Height = 20,
            Margin = new Thickness(4, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        border.Bind(Border.BackgroundProperty, border.GetResourceObservable("Theme.Border"));
        return border;
    }

    private static Border CreateVersionBadge(string version)
    {
        var label = new TextBlock
        {
            Text = version,
            FontSize = 10.5,
            FontWeight = FontWeight.Medium,
            VerticalAlignment = VerticalAlignment.Center
        };
        label.Bind(TextBlock.ForegroundProperty, label.GetResourceObservable("Theme.MutedForeground"));

        var badge = new Border
        {
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(6, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Child = label
        };
        badge.Bind(Border.BackgroundProperty, badge.GetResourceObservable("Theme.Secondary"));
        badge.Bind(Border.BorderBrushProperty, badge.GetResourceObservable("Theme.Border"));
        return badge;
    }

    private static Border CreateRowCard(Control child)
    {
        var card = new Border
        {
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 8),
            Child = child
        };
        card.Bind(Border.BackgroundProperty, card.GetResourceObservable("Theme.Card"));
        card.Bind(Border.BorderBrushProperty, card.GetResourceObservable("Theme.Border"));
        return card;
    }
}
