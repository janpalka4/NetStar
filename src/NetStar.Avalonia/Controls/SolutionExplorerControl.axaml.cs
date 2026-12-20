using System.Collections.ObjectModel;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using NetStar.Avalonia.Localization;
using NetStar.Core.Explorer;
using NetStar.Sdk;

namespace NetStar.Avalonia.Controls;

public partial class SolutionExplorerControl : UserControl
{
    private readonly ObservableCollection<ExplorerNodeViewModel> _roots = [];
    private ExplorerService? _explorerService;
    private IThemeService? _themeService;
    private IExplorerProvider? _activeProvider;
    private string? _rootPath;
    private CancellationTokenSource? _loadCts;
    private IDisposable? _watcher;

    public event EventHandler<ExplorerNode>? FileOpened;

    public SolutionExplorerControl()
    {
        InitializeComponent();
        ExplorerTree.ItemsSource = _roots;
    }

    public void Initialize(ExplorerService explorerService, IThemeService themeService)
    {
        if (_explorerService is not null)
        {
            _explorerService.ProvidersChanged -= OnProvidersChanged;
        }

        if (_themeService is not null)
        {
            _themeService.ThemeChanged -= OnThemeChanged;
        }

        Loc.LanguageChanged -= OnLanguageChanged;

        _explorerService = explorerService;
        _themeService = themeService;
        _explorerService.ProvidersChanged += OnProvidersChanged;
        _themeService.ThemeChanged += OnThemeChanged;
        Loc.LanguageChanged += OnLanguageChanged;
        ApplyLocalization();
    }

    private void ApplyLocalization()
    {
        HeaderTitleText.Text = (_activeProvider is null ||
                                string.Equals(_activeProvider.Id, FileSystemExplorerProvider.ProviderId, StringComparison.OrdinalIgnoreCase))
            ? Loc.Get("explorer.header")
            : _activeProvider.DisplayName.ToUpperInvariant();
        ToolTip.SetTip(RefreshButton, Loc.Get("explorer.refreshTip"));
        EmptyStateText.Text = Loc.Get("explorer.empty");
    }

    private void OnLanguageChanged(object? sender, string languageCode) =>
        Dispatcher.UIThread.Post(ApplyLocalization);

    public async Task LoadRootAsync(string? rootPath)
    {
        _rootPath = rootPath;
        await ReloadAsync();
    }

    public async Task ReloadAsync()
    {
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = new CancellationTokenSource();
        var ct = _loadCts.Token;

        StopWatching();
        _roots.Clear();

        if (string.IsNullOrWhiteSpace(_rootPath) || _explorerService is null || !Directory.Exists(_rootPath))
        {
            _activeProvider = _explorerService?.DefaultProvider;
            ApplyLocalization();
            EmptyStateText.IsVisible = true;
            ExplorerTree.IsVisible = false;
            return;
        }

        _activeProvider = _explorerService.ResolveProvider(_rootPath);
        ApplyLocalization();

        IReadOnlyList<ExplorerNode> roots;
        try
        {
            roots = await _activeProvider.GetRootsAsync(_rootPath, ct);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        foreach (var root in roots)
        {
            var vm = CreateNodeViewModel(root);
            _roots.Add(vm);
            if (vm.IsDirectory && vm.HasChildren)
            {
                vm.IsExpanded = true;
            }
        }

        EmptyStateText.IsVisible = _roots.Count == 0;
        ExplorerTree.IsVisible = _roots.Count > 0;

        StartWatching(_rootPath);
    }

    private void StartWatching(string rootPath)
    {
        StopWatching();
        if (_activeProvider is IExplorerChangeNotifier notifier)
        {
            _watcher = notifier.Watch(rootPath, changedDir =>
                Dispatcher.UIThread.Post(() => _ = HandleExternalChangeAsync(changedDir)));
        }
    }

    private void StopWatching()
    {
        _watcher?.Dispose();
        _watcher = null;
    }

    private async Task HandleExternalChangeAsync(string? changedDirectory)
    {
        if (_activeProvider is null || string.IsNullOrWhiteSpace(_rootPath))
        {
            return;
        }

        var ct = _loadCts?.Token ?? CancellationToken.None;
        if (changedDirectory is not null)
        {
            var targetNode = FindNodeByPath(_roots, changedDirectory);
            if (targetNode is null || !targetNode.ChildrenLoaded)
            {
                return;
            }

            await RefreshNodeChildrenAsync(targetNode, ct);
            return;
        }

        var expandedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        CollectExpandedPaths(_roots, expandedPaths);

        await ReloadAsync();
        await RestoreExpandedPathsAsync(_roots, expandedPaths, _loadCts?.Token ?? CancellationToken.None);
    }

    private async Task RefreshNodeChildrenAsync(ExplorerNodeViewModel parent, CancellationToken ct)
    {
        if (_activeProvider is null || !parent.IsDirectory)
        {
            return;
        }

        var expandedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        CollectExpandedPaths(parent.Children, expandedPaths);

        IReadOnlyList<ExplorerNode> children;
        try
        {
            children = await _activeProvider.GetChildrenAsync(parent.Model, ct);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (ct.IsCancellationRequested)
        {
            return;
        }

        parent.Children.Clear();
        foreach (var child in children)
        {
            parent.Children.Add(CreateNodeViewModel(child));
        }

        parent.ChildrenLoaded = true;
        await RestoreExpandedPathsAsync(parent.Children, expandedPaths, ct);
    }

    private async Task RestoreExpandedPathsAsync(
        IEnumerable<ExplorerNodeViewModel> nodes,
        HashSet<string> expandedPaths,
        CancellationToken ct)
    {
        if (expandedPaths.Count == 0 || _activeProvider is null)
        {
            return;
        }

        foreach (var node in nodes.ToList())
        {
            if (ct.IsCancellationRequested)
            {
                return;
            }

            if (node.IsDirectory && expandedPaths.Contains(node.FullPath))
            {
                if (!node.ChildrenLoaded)
                {
                    await RefreshNodeChildrenAsync(node, ct);
                }

                node.IsExpanded = true;
                await RestoreExpandedPathsAsync(node.Children, expandedPaths, ct);
            }
        }
    }

    private static ExplorerNodeViewModel? FindNodeByPath(
        IEnumerable<ExplorerNodeViewModel> nodes,
        string fullPath)
    {
        var normalized = Path.GetFullPath(fullPath);
        foreach (var node in nodes)
        {
            if (node.IsPlaceholder)
            {
                continue;
            }

            if (string.Equals(Path.GetFullPath(node.FullPath), normalized, StringComparison.OrdinalIgnoreCase))
            {
                return node;
            }

            var found = FindNodeByPath(node.Children, normalized);
            if (found is not null)
            {
                return found;
            }
        }

        return null;
    }

    private static void CollectExpandedPaths(
        IEnumerable<ExplorerNodeViewModel> nodes,
        HashSet<string> expandedPaths)
    {
        foreach (var node in nodes)
        {
            if (node.IsPlaceholder || !node.IsDirectory)
            {
                continue;
            }

            if (node.IsExpanded)
            {
                expandedPaths.Add(node.FullPath);
                CollectExpandedPaths(node.Children, expandedPaths);
            }
        }
    }

    private ExplorerNodeViewModel CreateNodeViewModel(ExplorerNode node)
    {
        var vm = new ExplorerNodeViewModel(node);
        vm.PropertyChanged += OnNodePropertyChanged;
        return vm;
    }

    private async void OnNodePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(ExplorerNodeViewModel.IsExpanded) || sender is not ExplorerNodeViewModel vm)
        {
            return;
        }

        if (!vm.IsExpanded || vm.ChildrenLoaded || vm.IsLoading || !vm.IsDirectory || _activeProvider is null)
        {
            return;
        }

        vm.IsLoading = true;
        var ct = _loadCts?.Token ?? CancellationToken.None;
        try
        {
            var children = await _activeProvider.GetChildrenAsync(vm.Model, ct);
            if (ct.IsCancellationRequested)
            {
                return;
            }

            vm.Children.Clear();
            foreach (var child in children)
            {
                vm.Children.Add(CreateNodeViewModel(child));
            }

            vm.ChildrenLoaded = true;
        }
        catch (OperationCanceledException)
        {
            // Ignorováno při zrušení obnovení.
        }
        finally
        {
            vm.IsLoading = false;
        }
    }

    private void OnRefreshClicked(object? sender, RoutedEventArgs e)
    {
        _ = ReloadAsync();
    }

    private void OnTreeTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is not Visual source)
        {
            return;
        }

        // Ignore clicks on the built-in expander chevron so the folder doesn't toggle twice.
        if (source.FindAncestorOfType<ToggleButton>(includeSelf: true) is not null)
        {
            return;
        }

        var item = source.FindAncestorOfType<TreeViewItem>(includeSelf: true);
        if (item?.DataContext is not ExplorerNodeViewModel vm || vm.IsPlaceholder)
        {
            return;
        }

        ExplorerTree.SelectedItem = vm;
        if (vm.IsDirectory)
        {
            vm.IsExpanded = !vm.IsExpanded;
        }
        else
        {
            FileOpened?.Invoke(this, vm.Model);
        }

        e.Handled = true;
    }

    private void OnTreeKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            OpenSelectedIfFile();
            e.Handled = true;
        }
    }

    private void OpenSelectedIfFile()
    {
        if (ExplorerTree.SelectedItem is ExplorerNodeViewModel vm && !vm.IsPlaceholder && !vm.IsDirectory)
        {
            FileOpened?.Invoke(this, vm.Model);
        }
    }

    private void OnProvidersChanged(object? sender, EventArgs e)
    {
        Dispatcher.UIThread.Post(() => _ = ReloadAsync());
    }

    private void OnThemeChanged(object? sender, ThemeDefinition e)
    {
        Dispatcher.UIThread.Post(() =>
        {
            foreach (var root in _roots)
            {
                root.RefreshThemeResources();
            }
        });
    }

    protected override void OnAttachedToVisualTree(global::Avalonia.VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (_explorerService is not null)
        {
            _explorerService.ProvidersChanged -= OnProvidersChanged;
            _explorerService.ProvidersChanged += OnProvidersChanged;
        }

        if (_themeService is not null)
        {
            _themeService.ThemeChanged -= OnThemeChanged;
            _themeService.ThemeChanged += OnThemeChanged;
        }

        Loc.LanguageChanged -= OnLanguageChanged;
        Loc.LanguageChanged += OnLanguageChanged;
        ApplyLocalization();

        if (!string.IsNullOrWhiteSpace(_rootPath) && _activeProvider is not null)
        {
            StartWatching(_rootPath);
        }

        foreach (var root in _roots)
        {
            root.RefreshThemeResources();
        }
    }

    protected override void OnDetachedFromVisualTree(global::Avalonia.VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_explorerService is not null)
        {
            _explorerService.ProvidersChanged -= OnProvidersChanged;
        }

        if (_themeService is not null)
        {
            _themeService.ThemeChanged -= OnThemeChanged;
        }

        Loc.LanguageChanged -= OnLanguageChanged;

        StopWatching();
        if (_loadCts is not null)
        {
            var cts = _loadCts;
            _loadCts = null;
            cts.Cancel();
            cts.Dispose();
        }
    }
}
