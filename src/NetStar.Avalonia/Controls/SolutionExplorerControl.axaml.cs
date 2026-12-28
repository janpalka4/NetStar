using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using NetStar.Avalonia.Localization;
using NetStar.Core.Editor;
using NetStar.Core.Explorer;
using NetStar.Sdk;

namespace NetStar.Avalonia.Controls;

public partial class SolutionExplorerControl : UserControl
{
    private readonly ObservableCollection<ExplorerNodeViewModel> _roots = [];
    private ExplorerService? _explorerService;
    private IThemeService? _themeService;
    private LanguageProviderRegistry? _languageProviders;
    private IExplorerProvider? _activeProvider;
    private string? _rootPath;
    private CancellationTokenSource? _loadCts;
    private IDisposable? _watcher;
    private (string Path, bool IsCut)? _clipboardEntry;
    private Func<IReadOnlyList<UiContextMenuItemRegistration>>? _pluginContextMenuProvider;

    public void AttachPluginContextMenuProvider(Func<IReadOnlyList<UiContextMenuItemRegistration>> provider) =>
        _pluginContextMenuProvider = provider;

    public event EventHandler<ExplorerNode>? FileOpened;
    public event EventHandler<string>? PathDeleted;
    public event EventHandler<(string OldPath, string NewPath)>? PathRenamed;
    public event EventHandler<(string OldPath, string NewPath)>? FileMoved;

    public SolutionExplorerControl()
    {
        InitializeComponent();
        ExplorerTree.ItemsSource = _roots;
        ExplorerTree.AddHandler(PointerPressedEvent, OnTreePointerPressed, RoutingStrategies.Tunnel);
        ExplorerTree.AddHandler(PointerMovedEvent, OnTreePointerMoved, RoutingStrategies.Tunnel);
        ExplorerTree.AddHandler(KeyDownEvent, OnTreeKeyDown, RoutingStrategies.Tunnel);
        DragDrop.SetAllowDrop(ExplorerTree, true);
        ExplorerTree.AddHandler(DragDrop.DragOverEvent, OnTreeDragOver);
        ExplorerTree.AddHandler(DragDrop.DropEvent, OnTreeDrop);
    }

    private Point _dragStartPoint;
    private ExplorerNodeViewModel? _dragCandidate;
    private bool _isDraggingNode;

    private async void OnTreePointerMoved(object? sender, PointerEventArgs e)
    {
        if (_dragCandidate is null || _isDraggingNode || !e.GetCurrentPoint(ExplorerTree).Properties.IsLeftButtonPressed)
        {
            return;
        }

        var current = e.GetPosition(ExplorerTree);
        if (Math.Abs(current.X - _dragStartPoint.X) < 6 && Math.Abs(current.Y - _dragStartPoint.Y) < 6)
        {
            return;
        }

        _isDraggingNode = true;
        try
        {
            var data = new DataObject();
            data.Set("netstar.explorer.path", _dragCandidate.FullPath);
            await DragDrop.DoDragDrop(e, data, DragDropEffects.Move);
        }
        finally
        {
            _isDraggingNode = false;
            _dragCandidate = null;
        }
    }

    private void OnTreeDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = e.Data.Contains("netstar.explorer.path") ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    private async void OnTreeDrop(object? sender, DragEventArgs e)
    {
        if (!e.Data.Contains("netstar.explorer.path") ||
            e.Data.Get("netstar.explorer.path") is not string sourcePath ||
            e.Source is not Visual source)
        {
            return;
        }

        var targetItem = source.FindAncestorOfType<TreeViewItem>(includeSelf: true);
        if (targetItem?.DataContext is not ExplorerNodeViewModel targetVm || targetVm.IsPlaceholder)
        {
            return;
        }

        var targetDir = targetVm.IsDirectory ? targetVm.FullPath : Path.GetDirectoryName(targetVm.FullPath);
        if (string.IsNullOrWhiteSpace(targetDir) ||
            string.Equals(Path.GetDirectoryName(sourcePath), targetDir, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        try
        {
            var destPath = FileSystemOperations.CopyOrMove(sourcePath, targetDir, move: true);
            if (File.Exists(destPath))
            {
                FileMoved?.Invoke(this, (sourcePath, destPath));
            }

            await ReloadAsync();
        }
        catch (Exception ex)
        {
            await ExplorerDialogs.ShowErrorAsync(GetOwnerWindow(), ex.Message);
        }

        e.Handled = true;
    }

    public void Initialize(ExplorerService explorerService, IThemeService themeService, LanguageProviderRegistry? languageProviders = null)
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
        _languageProviders = languageProviders;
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
        else if (e.Key == Key.F2 && ExplorerTree.SelectedItem is ExplorerNodeViewModel vm && !vm.IsPlaceholder && !IsWorkspaceRoot(vm))
        {
            _ = RenameNodeAsync(vm);
            e.Handled = true;
        }
        else if (e.Key == Key.Delete && ExplorerTree.SelectedItem is ExplorerNodeViewModel delVm && !delVm.IsPlaceholder && !IsWorkspaceRoot(delVm))
        {
            _ = DeleteNodeAsync(delVm);
            e.Handled = true;
        }
    }

    private void OnTreePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        var props = e.GetCurrentPoint(ExplorerTree).Properties;
        if (props.IsLeftButtonPressed && e.Source is Visual leftSource)
        {
            var leftItem = leftSource.FindAncestorOfType<TreeViewItem>(includeSelf: true);
            if (leftItem?.DataContext is ExplorerNodeViewModel leftVm && !leftVm.IsPlaceholder && !IsWorkspaceRoot(leftVm))
            {
                _dragStartPoint = e.GetPosition(ExplorerTree);
                _dragCandidate = leftVm;
            }
            else
            {
                _dragCandidate = null;
            }
        }

        if (!props.IsRightButtonPressed)
        {
            return;
        }

        if (e.Source is not Visual source)
        {
            return;
        }

        var item = source.FindAncestorOfType<TreeViewItem>(includeSelf: true);
        if (item?.DataContext is not ExplorerNodeViewModel vm || vm.IsPlaceholder)
        {
            return;
        }

        ExplorerTree.SelectedItem = vm;
        var menu = BuildContextMenu(vm);
        menu.Placement = PlacementMode.Pointer;
        menu.Open(item);
        e.Handled = true;
    }

    private ContextMenu BuildContextMenu(ExplorerNodeViewModel vm)
    {
        var menu = new ContextMenu();
        var isRoot = IsWorkspaceRoot(vm);

        if (vm.IsDirectory)
        {
            menu.Items.Add(CreateMenuItem(Loc.Get("explorer.ctx.newFile"), () => _ = CreateEntryAsync(vm, isDirectory: false)));
            menu.Items.Add(CreateMenuItem(Loc.Get("explorer.ctx.newFolder"), () => _ = CreateEntryAsync(vm, isDirectory: true)));
            menu.Items.Add(new Separator());
            menu.Items.Add(CreateMenuItem(Loc.Get("explorer.ctx.cut"), () => _clipboardEntry = (vm.FullPath, true), isEnabled: !isRoot));
            menu.Items.Add(CreateMenuItem(Loc.Get("explorer.ctx.copy"), () => _clipboardEntry = (vm.FullPath, false), isEnabled: !isRoot));
            menu.Items.Add(CreateMenuItem(Loc.Get("explorer.ctx.paste"), () => _ = PasteIntoAsync(vm), isEnabled: _clipboardEntry is not null));
            menu.Items.Add(new Separator());
            menu.Items.Add(CreateMenuItem(Loc.Get("explorer.ctx.rename"), () => _ = RenameNodeAsync(vm), isEnabled: !isRoot));
            menu.Items.Add(CreateMenuItem(Loc.Get("explorer.ctx.delete"), () => _ = DeleteNodeAsync(vm), isEnabled: !isRoot));
            menu.Items.Add(new Separator());
            menu.Items.Add(CreateMenuItem(Loc.Get("explorer.ctx.copyPath"), () => _ = CopyToClipboardAsync(vm.FullPath)));
            menu.Items.Add(CreateMenuItem(Loc.Get("explorer.ctx.copyRelativePath"), () => _ = CopyToClipboardAsync(GetRelativePath(vm.FullPath))));
            menu.Items.Add(CreateMenuItem(Loc.Get("explorer.ctx.reveal"), () => RevealInFileManager(vm.FullPath)));
            menu.Items.Add(new Separator());
            menu.Items.Add(CreateMenuItem(Loc.Get("explorer.ctx.refresh"), () => _ = RefreshNodeChildrenAsync(vm, _loadCts?.Token ?? CancellationToken.None)));
            menu.Items.Add(CreateMenuItem(Loc.Get("explorer.ctx.properties"), () => _ = ShowPropertiesAsync(vm)));
        }
        else
        {
            menu.Items.Add(CreateMenuItem(Loc.Get("explorer.ctx.open"), () => FileOpened?.Invoke(this, vm.Model)));
            menu.Items.Add(new Separator());
            menu.Items.Add(CreateMenuItem(Loc.Get("explorer.ctx.cut"), () => _clipboardEntry = (vm.FullPath, true)));
            menu.Items.Add(CreateMenuItem(Loc.Get("explorer.ctx.copy"), () => _clipboardEntry = (vm.FullPath, false)));
            menu.Items.Add(new Separator());
            menu.Items.Add(CreateMenuItem(Loc.Get("explorer.ctx.rename"), () => _ = RenameNodeAsync(vm)));
            menu.Items.Add(CreateMenuItem(Loc.Get("explorer.ctx.delete"), () => _ = DeleteNodeAsync(vm)));
            menu.Items.Add(new Separator());
            menu.Items.Add(CreateMenuItem(Loc.Get("explorer.ctx.copyPath"), () => _ = CopyToClipboardAsync(vm.FullPath)));
            menu.Items.Add(CreateMenuItem(Loc.Get("explorer.ctx.copyRelativePath"), () => _ = CopyToClipboardAsync(GetRelativePath(vm.FullPath))));
            menu.Items.Add(CreateMenuItem(Loc.Get("explorer.ctx.reveal"), () => RevealInFileManager(Path.GetDirectoryName(vm.FullPath) ?? vm.FullPath)));
            menu.Items.Add(new Separator());
            menu.Items.Add(CreateMenuItem(Loc.Get("explorer.ctx.properties"), () => _ = ShowPropertiesAsync(vm)));
        }

        AppendPluginContextMenuItems(menu, vm);
        return menu;
    }

    private void AppendPluginContextMenuItems(ContextMenu menu, ExplorerNodeViewModel vm)
    {
        var items = _pluginContextMenuProvider?.Invoke();
        if (items is null || items.Count == 0)
        {
            return;
        }

        var ctx = new UiFileContext(vm.FullPath, vm.IsDirectory, _rootPath);
        var visibleItems = items
            .Where(i => i.IsVisible is null || i.IsVisible(ctx))
            .ToList();
        if (visibleItems.Count == 0)
        {
            return;
        }

        menu.Items.Add(new Separator());

        var groups = new Dictionary<string, MenuItem>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in visibleItems)
        {
            var isEnabled = entry.IsEnabled is null || entry.IsEnabled(ctx);
            var menuItem = CreateMenuItem(entry.Header, () => _ = entry.OnClick(ctx), isEnabled);

            if (string.IsNullOrWhiteSpace(entry.Group))
            {
                menu.Items.Add(menuItem);
                continue;
            }

            if (!groups.TryGetValue(entry.Group, out var groupItem))
            {
                groupItem = new MenuItem { Header = entry.Group };
                groups[entry.Group] = groupItem;
                menu.Items.Add(groupItem);
            }

            groupItem.Items.Add(menuItem);
        }
    }

    private static MenuItem CreateMenuItem(string header, Action action, bool isEnabled = true)
    {
        var item = new MenuItem { Header = header, IsEnabled = isEnabled };
        item.Click += (_, _) => action();
        return item;
    }

    private bool IsWorkspaceRoot(ExplorerNodeViewModel vm)
    {
        if (string.IsNullOrWhiteSpace(_rootPath))
        {
            return false;
        }

        return string.Equals(
            Path.GetFullPath(vm.FullPath),
            Path.GetFullPath(_rootPath),
            StringComparison.OrdinalIgnoreCase);
    }

    private Window? GetOwnerWindow() => TopLevel.GetTopLevel(this) as Window;

    private string GetRelativePath(string fullPath)
    {
        if (string.IsNullOrWhiteSpace(_rootPath))
        {
            return fullPath;
        }

        try
        {
            return Path.GetRelativePath(_rootPath, fullPath);
        }
        catch
        {
            return fullPath;
        }
    }

    private async Task CopyToClipboardAsync(string text)
    {
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is not null)
        {
            await clipboard.SetTextAsync(text);
        }
    }

    private static void RevealInFileManager(string directoryPath)
    {
        if (string.IsNullOrWhiteSpace(directoryPath) || !Directory.Exists(directoryPath))
        {
            return;
        }

        try
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", directoryPath) { UseShellExecute = true });
            }
            else if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
            {
                Process.Start(new ProcessStartInfo("open", directoryPath) { UseShellExecute = false });
            }
            else
            {
                Process.Start(new ProcessStartInfo("xdg-open", directoryPath) { UseShellExecute = false });
            }
        }
        catch
        {
            // Ignore OS opener failures.
        }
    }

    private async Task CreateEntryAsync(ExplorerNodeViewModel parentDir, bool isDirectory)
    {
        var owner = GetOwnerWindow();
        var title = Loc.Get(isDirectory ? "explorer.ctx.newFolder" : "explorer.ctx.newFile");
        var label = Loc.Get(isDirectory ? "explorer.prompt.newFolderName" : "explorer.prompt.newFileName");
        var name = await ExplorerDialogs.ShowTextInputAsync(owner, title, label, string.Empty, Loc.Get("welcome.createButton"));
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        try
        {
            var createdPath = isDirectory
                ? FileSystemOperations.CreateDirectory(parentDir.FullPath, name)
                : FileSystemOperations.CreateFile(parentDir.FullPath, name);

            if (!isDirectory && _languageProviders is not null)
            {
                var templateProvider = _languageProviders.GetFileTemplateProvider(createdPath);
                var initialContent = templateProvider?.CreateInitialContent(createdPath, _rootPath);
                if (!string.IsNullOrEmpty(initialContent))
                {
                    await File.WriteAllTextAsync(createdPath, initialContent);
                }
            }

            parentDir.IsExpanded = true;
            await RefreshNodeChildrenAsync(parentDir, _loadCts?.Token ?? CancellationToken.None);

            if (!isDirectory)
            {
                var fileNode = new ExplorerNode(
                    Id: createdPath,
                    Name: Path.GetFileName(createdPath),
                    FullPath: createdPath,
                    IsDirectory: false,
                    IconKey: FileSystemExplorerProvider.ResolveFileIconKey(Path.GetFileName(createdPath)),
                    HasChildren: false);
                FileOpened?.Invoke(this, fileNode);
            }
        }
        catch (Exception ex)
        {
            await ExplorerDialogs.ShowErrorAsync(owner, ex.Message);
        }
    }

    private async Task RenameNodeAsync(ExplorerNodeViewModel vm)
    {
        var owner = GetOwnerWindow();
        var newName = await ExplorerDialogs.ShowTextInputAsync(
            owner,
            Loc.Get("explorer.ctx.rename"),
            Loc.Get("explorer.prompt.rename"),
            vm.Name,
            Loc.Get("explorer.ctx.rename"));

        if (string.IsNullOrWhiteSpace(newName) || string.Equals(newName, vm.Name, StringComparison.Ordinal))
        {
            return;
        }

        try
        {
            var renamedPath = FileSystemOperations.Rename(vm.FullPath, newName);
            PathRenamed?.Invoke(this, (vm.FullPath, renamedPath));
            var parentDir = Path.GetDirectoryName(vm.FullPath);
            if (!string.IsNullOrWhiteSpace(parentDir) && FindNodeByPath(_roots, parentDir) is { } parentNode)
            {
                await RefreshNodeChildrenAsync(parentNode, _loadCts?.Token ?? CancellationToken.None);
            }
            else
            {
                await ReloadAsync();
            }
        }
        catch (Exception ex)
        {
            await ExplorerDialogs.ShowErrorAsync(owner, ex.Message);
        }
    }

    private async Task DeleteNodeAsync(ExplorerNodeViewModel vm)
    {
        var owner = GetOwnerWindow();
        var confirmed = await ExplorerDialogs.ShowConfirmDeleteAsync(owner, vm.Name, vm.IsDirectory);
        if (!confirmed)
        {
            return;
        }

        try
        {
            FileSystemOperations.Delete(vm.FullPath);
            PathDeleted?.Invoke(this, vm.FullPath);
            var parentDir = Path.GetDirectoryName(vm.FullPath);
            if (!string.IsNullOrWhiteSpace(parentDir) && FindNodeByPath(_roots, parentDir) is { } parentNode)
            {
                await RefreshNodeChildrenAsync(parentNode, _loadCts?.Token ?? CancellationToken.None);
            }
            else
            {
                await ReloadAsync();
            }
        }
        catch (Exception ex)
        {
            await ExplorerDialogs.ShowErrorAsync(owner, ex.Message);
        }
    }

    private async Task PasteIntoAsync(ExplorerNodeViewModel targetDir)
    {
        if (_clipboardEntry is not { } clip)
        {
            return;
        }

        var owner = GetOwnerWindow();
        try
        {
            var destPath = FileSystemOperations.CopyOrMove(clip.Path, targetDir.FullPath, clip.IsCut);
            if (clip.IsCut)
            {
                var sourceParent = Path.GetDirectoryName(clip.Path);
                _clipboardEntry = null;
                if (File.Exists(destPath))
                {
                    FileMoved?.Invoke(this, (clip.Path, destPath));
                }

                if (!string.IsNullOrWhiteSpace(sourceParent) && FindNodeByPath(_roots, sourceParent) is { } sourceParentNode)
                {
                    await RefreshNodeChildrenAsync(sourceParentNode, _loadCts?.Token ?? CancellationToken.None);
                }
            }

            targetDir.IsExpanded = true;
            await RefreshNodeChildrenAsync(targetDir, _loadCts?.Token ?? CancellationToken.None);
        }
        catch (Exception ex)
        {
            await ExplorerDialogs.ShowErrorAsync(owner, ex.Message);
        }
    }

    private async Task ShowPropertiesAsync(ExplorerNodeViewModel vm)
    {
        var owner = GetOwnerWindow();
        try
        {
            var props = await Task.Run(() => FileSystemOperations.GetProperties(vm.FullPath));
            await ExplorerDialogs.ShowPropertiesAsync(owner, props);
        }
        catch (Exception ex)
        {
            await ExplorerDialogs.ShowErrorAsync(owner, ex.Message);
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
