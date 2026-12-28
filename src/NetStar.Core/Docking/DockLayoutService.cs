using System.Text.Json;

namespace NetStar.Core.Docking;

public enum DockZone
{
    Left,
    Right,
    Bottom,
    Center,
    Floating
}

public sealed record DockPanelState(
    string Id,
    string Title,
    DockZone Zone,
    bool IsVisible = true,
    int Order = 0,
    DockZone LastDockedZone = DockZone.Left);

public sealed class DockLayoutSnapshot
{
    public double LeftWidth { get; set; } = 260;
    public double RightWidth { get; set; } = 260;
    public double BottomHeight { get; set; } = 180;
    public List<DockPanelState> Panels { get; set; } = [];
    public DockNode? RootNode { get; set; }
}

public sealed class DockLayoutService
{
    public const string ExplorerPanelId = "explorer";
    public const string WorkspacePanelId = "workspace";
    public const string OutputPanelId = "output";
    public const string ErrorListPanelId = "errors";
    public const string TerminalPanelId = "terminal";
    public const string PropertiesPanelId = "properties";
    public const string DebugCallStackPanelId = "debug.callStack";
    public const string DebugVariablesPanelId = "debug.variables";
    public const string DebugWatchPanelId = "debug.watch";
    public const string DebugImmediatePanelId = "debug.immediate";
    public const string DebugBreakpointsPanelId = "debug.breakpoints";
    public const string DebugModulesPanelId = "debug.modules";
    public const string StackTraceExplorerPanelId = "debug.stackTrace";
    public const string CallHierarchyPanelId = "editor.callHierarchy";
    public const string SqlExplorerPanelId = "sql.explorer";
    public const string SqlResultsPanelId = "sql.results";
    public const string SqlPlanPanelId = "sql.plan";
    public const string SqlDiffPanelId = "sql.diff";
    public const string ScratchesPanelId = "scratches";
    public const string TestExplorerPanelId = "testExplorer";
    public const string NuGetManagerPanelId = "nugetManager";
    public const string DocumentPanelPrefix = "doc:";

    public const double MinSideWidth = 160;
    public const double MaxSideWidth = 600;
    public const double MinBottomHeight = 100;
    public const double MaxBottomHeight = 450;
    public const double MinSplitRatio = 0.10;
    public const double MaxSplitRatio = 0.90;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly string _storageFilePath;
    private readonly Dictionary<string, DockPanelState> _panels = new(StringComparer.OrdinalIgnoreCase);

    public double LeftWidth { get; private set; } = 260;
    public double RightWidth { get; private set; } = 260;
    public double BottomHeight { get; private set; } = 180;
    public DockNode? RootNode { get; private set; }

    public IReadOnlyCollection<DockPanelState> Panels => _panels.Values.ToList();

    public event EventHandler? LayoutChanged;

    public DockLayoutService(string? storageFilePath = null)
    {
        if (string.IsNullOrWhiteSpace(storageFilePath))
        {
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            _storageFilePath = Path.Combine(appData, "NetStar", "dock-layout.json");
        }
        else
        {
            _storageFilePath = storageFilePath;
        }

        Load();
    }

    public DockPanelState? GetPanel(string panelId) =>
        _panels.GetValueOrDefault(panelId);

    public IReadOnlyList<DockPanelState> GetPanelsInZone(DockZone zone, bool visibleOnly = true) =>
        _panels.Values
            .Where(p => p.Zone == zone && (!visibleOnly || p.IsVisible))
            .OrderBy(p => p.Order)
            .ThenBy(p => p.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();

    public void EnsurePanel(string id, string title, DockZone defaultZone, bool defaultVisible = true)
    {
        if (_panels.ContainsKey(id))
        {
            return;
        }

        var order = _panels.Values.Count(p => p.Zone == defaultZone);
        _panels[id] = new DockPanelState(id, title, defaultZone, defaultVisible, order, defaultZone);

        if (defaultZone != DockZone.Floating)
        {
            EnsurePanelInTree(id, defaultZone);
        }
    }

    /// <summary>
    /// Rekurzivně zadokuje panel <paramref name="panelId"/> relativně k listovému uzlu obsahujícímu <paramref name="targetPanelId"/>
    /// (přidání jako záložku přes <see cref="DockDropPosition.Center"/> nebo rozdělení split uzlem).
    /// </summary>
    public bool DockPanelRelative(string panelId, string targetPanelId, DockDropPosition position, bool persist = true)
    {
        if (string.IsNullOrWhiteSpace(panelId) ||
            string.IsNullOrWhiteSpace(targetPanelId) ||
            !_panels.TryGetValue(panelId, out var panel) ||
            !_panels.TryGetValue(targetPanelId, out var targetPanel))
        {
            return false;
        }

        var currentTargetLeaf = FindLeafContaining(RootNode, targetPanelId);
        if (currentTargetLeaf is null)
        {
            return false;
        }

        // Pokud je panel jediný v cílovém listu a uživatel ho pustí na týž list, nic neděláme.
        if (currentTargetLeaf.PanelIds.Count == 1 &&
            string.Equals(currentTargetLeaf.PanelIds[0], panelId, StringComparison.OrdinalIgnoreCase) &&
            panel.IsVisible && panel.Zone != DockZone.Floating)
        {
            return false;
        }

        if (string.Equals(panelId, targetPanelId, StringComparison.OrdinalIgnoreCase) && position == DockDropPosition.Center)
        {
            currentTargetLeaf.ActivePanelId = panelId;
            return false;
        }

        // Pokud uživatel splituje aktivní tab vůči jeho vlastnímu panelu (který má >1 tab),
        // použijeme jako kotvu jiný tab ze stejného listu, aby se rozdělila správná tab skupina.
        var effectiveTargetPanelId = targetPanelId;
        if (string.Equals(panelId, targetPanelId, StringComparison.OrdinalIgnoreCase))
        {
            var sibling = currentTargetLeaf.PanelIds.FirstOrDefault(id =>
                !string.Equals(id, panelId, StringComparison.OrdinalIgnoreCase));
            if (sibling is null)
            {
                return false;
            }

            effectiveTargetPanelId = sibling;
        }

        RootNode = RemovePanelFromTree(RootNode, panelId);

        var targetLeafAfterRemoval = FindLeafContaining(RootNode, effectiveTargetPanelId);
        if (targetLeafAfterRemoval is null)
        {
            RootNode = AddPanelAtRootEdge(RootNode, panelId, MapDropToZone(position));
        }
        else if (position == DockDropPosition.Center)
        {
            if (!targetLeafAfterRemoval.PanelIds.Contains(panelId, StringComparer.OrdinalIgnoreCase))
            {
                targetLeafAfterRemoval.PanelIds.Add(panelId);
            }

            targetLeafAfterRemoval.ActivePanelId = panelId;
        }
        else
        {
            var newLeaf = new DockLeafNode
            {
                PanelIds = [panelId],
                ActivePanelId = panelId
            };

            var (orientation, newFirst) = position switch
            {
                DockDropPosition.Left => (DockSplitOrientation.Horizontal, true),
                DockDropPosition.Right => (DockSplitOrientation.Horizontal, false),
                DockDropPosition.Top => (DockSplitOrientation.Vertical, true),
                DockDropPosition.Bottom => (DockSplitOrientation.Vertical, false),
                _ => (DockSplitOrientation.Horizontal, false)
            };

            var split = new DockSplitNode
            {
                Orientation = orientation,
                Ratio = 0.5,
                First = newFirst ? newLeaf : targetLeafAfterRemoval,
                Second = newFirst ? targetLeafAfterRemoval : newLeaf
            };

            RootNode = ReplaceNode(RootNode, targetLeafAfterRemoval.Id, split);
        }

        var nextZone = position == DockDropPosition.Center ? targetPanel.Zone : MapDropToZone(position);
        if (nextZone == DockZone.Floating)
        {
            nextZone = DockZone.Center;
        }

        _panels[panelId] = panel with
        {
            Zone = nextZone,
            IsVisible = true,
            LastDockedZone = nextZone
        };

        if (persist)
        {
            Save();
        }

        LayoutChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public bool ActivatePanel(string panelId, bool persist = false)
    {
        var leaf = FindLeafContaining(RootNode, panelId);
        if (leaf is null)
        {
            return false;
        }

        leaf.ActivePanelId = panelId;
        if (persist)
        {
            Save();
        }

        LayoutChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public void SetSplitRatio(string splitNodeId, double ratio, bool persist = true)
    {
        if (double.IsNaN(ratio) || double.IsInfinity(ratio))
        {
            return;
        }

        var split = FindSplitById(RootNode, splitNodeId);
        if (split is null)
        {
            return;
        }

        split.Ratio = Math.Clamp(ratio, MinSplitRatio, MaxSplitRatio);
        if (persist)
        {
            Save();
        }
    }

    public bool MovePanel(string panelId, DockZone targetZone, bool persist = true)
    {
        if (!_panels.TryGetValue(panelId, out var panel))
        {
            return false;
        }

        if (panel.Zone == targetZone && panel.IsVisible)
        {
            return false;
        }

        var lastDocked = targetZone == DockZone.Floating
            ? (panel.Zone == DockZone.Floating ? panel.LastDockedZone : panel.Zone)
            : targetZone;

        var nextOrder = _panels.Values
            .Where(p => p.Zone == targetZone && !string.Equals(p.Id, panelId, StringComparison.OrdinalIgnoreCase))
            .Select(p => p.Order)
            .DefaultIfEmpty(-1)
            .Max() + 1;

        _panels[panelId] = panel with
        {
            Zone = targetZone,
            IsVisible = true,
            Order = nextOrder,
            LastDockedZone = lastDocked
        };

        RootNode = RemovePanelFromTree(RootNode, panelId);
        if (targetZone != DockZone.Floating)
        {
            RootNode = InsertPanelIntoZone(RootNode, panelId, targetZone);
        }

        if (persist)
        {
            Save();
        }

        LayoutChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public bool RemovePanel(string panelId, bool persist = true)
    {
        if (!_panels.Remove(panelId))
        {
            return false;
        }

        RootNode = RemovePanelFromTree(RootNode, panelId);

        if (persist)
        {
            Save();
        }

        LayoutChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public void AddOrMovePanel(string id, string title, DockZone targetZone, bool persist = false)
    {
        var lastDocked = targetZone == DockZone.Floating ? DockZone.Center : targetZone;
        var nextOrder = _panels.Values
            .Where(p => p.Zone == targetZone && !string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase))
            .Select(p => p.Order)
            .DefaultIfEmpty(-1)
            .Max() + 1;

        _panels[id] = new DockPanelState(id, title, targetZone, IsVisible: true, Order: nextOrder, LastDockedZone: lastDocked);

        RootNode = RemovePanelFromTree(RootNode, id);
        if (targetZone != DockZone.Floating)
        {
            RootNode = InsertPanelIntoZone(RootNode, id, targetZone);
        }

        if (persist)
        {
            Save();
        }

        LayoutChanged?.Invoke(this, EventArgs.Empty);
    }

    public bool UpdatePanelTitle(string panelId, string newTitle, bool persist = false)
    {
        if (!_panels.TryGetValue(panelId, out var panel) ||
            string.Equals(panel.Title, newTitle, StringComparison.Ordinal))
        {
            return false;
        }

        _panels[panelId] = panel with { Title = newTitle };
        if (persist)
        {
            Save();
        }

        LayoutChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public bool SetPanelVisible(string panelId, bool isVisible, bool persist = true)
    {
        if (!_panels.TryGetValue(panelId, out var panel) || panel.IsVisible == isVisible)
        {
            return false;
        }

        _panels[panelId] = panel with { IsVisible = isVisible };

        if (isVisible && panel.Zone != DockZone.Floating)
        {
            EnsurePanelInTree(panelId, panel.Zone);
            var leaf = FindLeafContaining(RootNode, panelId);
            if (leaf is not null)
            {
                leaf.ActivePanelId = panelId;
            }
        }

        if (persist)
        {
            Save();
        }

        LayoutChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public void SetZoneSize(DockZone zone, double size, bool persist = true)
    {
        if (double.IsNaN(size) || double.IsInfinity(size))
        {
            return;
        }

        switch (zone)
        {
            case DockZone.Left:
                LeftWidth = Math.Clamp(size, MinSideWidth, MaxSideWidth);
                break;
            case DockZone.Right:
                RightWidth = Math.Clamp(size, MinSideWidth, MaxSideWidth);
                break;
            case DockZone.Bottom:
                BottomHeight = Math.Clamp(size, MinBottomHeight, MaxBottomHeight);
                break;
            default:
                return;
        }

        if (persist)
        {
            Save();
        }
    }

    public void ResetToDefault(bool persist = true)
    {
        LeftWidth = 260;
        RightWidth = 260;
        BottomHeight = 180;
        _panels.Clear();
        SeedDefaultPanels();
        RootNode = BuildDefaultTree();

        if (persist)
        {
            Save();
        }

        LayoutChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Load()
    {
        _panels.Clear();
        RootNode = null;

        if (!File.Exists(_storageFilePath))
        {
            SeedDefaultPanels();
            RootNode = BuildDefaultTree();
            return;
        }

        try
        {
            var json = File.ReadAllText(_storageFilePath);
            var snapshot = JsonSerializer.Deserialize<DockLayoutSnapshot>(json, JsonOptions);
            if (snapshot is null || snapshot.Panels.Count == 0)
            {
                SeedDefaultPanels();
                RootNode = BuildDefaultTree();
                return;
            }

            LeftWidth = double.IsFinite(snapshot.LeftWidth)
                ? Math.Clamp(snapshot.LeftWidth, MinSideWidth, MaxSideWidth)
                : 260;
            RightWidth = double.IsFinite(snapshot.RightWidth)
                ? Math.Clamp(snapshot.RightWidth, MinSideWidth, MaxSideWidth)
                : 260;
            BottomHeight = double.IsFinite(snapshot.BottomHeight)
                ? Math.Clamp(snapshot.BottomHeight, MinBottomHeight, MaxBottomHeight)
                : 180;

            foreach (var panel in snapshot.Panels)
            {
                if (!string.IsNullOrWhiteSpace(panel.Id) &&
                    !string.Equals(panel.Id, "gitPanel", StringComparison.OrdinalIgnoreCase))
                {
                    _panels[panel.Id] = panel;
                }
            }

            RootNode = snapshot.RootNode is not null ? SanitizeTree(snapshot.RootNode) : null;
            SeedDefaultPanels();
            if (RootNode is null)
            {
                RootNode = BuildTreeFromPanels();
            }
            else
            {
                foreach (var panel in _panels.Values)
                {
                    if (panel.Zone != DockZone.Floating)
                    {
                        EnsurePanelInTree(panel.Id, panel.Zone);
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            _panels.Clear();
            SeedDefaultPanels();
            RootNode = BuildDefaultTree();
        }
    }

    public void Save()
    {
        try
        {
            var dir = Path.GetDirectoryName(_storageFilePath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var persistedPanels = _panels.Values
                .Where(p => !p.Id.StartsWith(DocumentPanelPrefix, StringComparison.OrdinalIgnoreCase))
                .ToList();

            var snapshot = new DockLayoutSnapshot
            {
                LeftWidth = LeftWidth,
                RightWidth = RightWidth,
                BottomHeight = BottomHeight,
                Panels = persistedPanels,
                RootNode = CloneTreeWithoutDynamicPanels(RootNode)
            };

            var json = JsonSerializer.Serialize(snapshot, JsonOptions);
            File.WriteAllText(_storageFilePath, json);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Ignoruje chybu zápisu do uživatelského nastavení.
        }
    }

    public bool HasVisiblePanel(DockNode? node)
    {
        return node switch
        {
            DockLeafNode leaf => leaf.PanelIds.Any(id => _panels.TryGetValue(id, out var p) && p.IsVisible && p.Zone != DockZone.Floating),
            DockSplitNode split => HasVisiblePanel(split.First) || HasVisiblePanel(split.Second),
            _ => false
        };
    }

    public List<DockPanelState> GetVisiblePanels(DockLeafNode leaf) =>
        leaf.PanelIds
            .Select(id => _panels.GetValueOrDefault(id))
            .Where(p => p is not null && p.IsVisible && p.Zone != DockZone.Floating)
            .Cast<DockPanelState>()
            .ToList();

    private void SeedDefaultPanels()
    {
        EnsurePanel(ExplorerPanelId, "Solution Explorer", DockZone.Left, defaultVisible: true);
        EnsurePanel(WorkspacePanelId, "Editor", DockZone.Center, defaultVisible: true);
        EnsurePanel(OutputPanelId, "Output", DockZone.Bottom, defaultVisible: true);
        EnsurePanel(ErrorListPanelId, "Error List", DockZone.Bottom, defaultVisible: true);
        EnsurePanel(TerminalPanelId, "Terminal", DockZone.Bottom, defaultVisible: false);
        EnsurePanel(PropertiesPanelId, "Properties", DockZone.Right, defaultVisible: false);
    }

    private static DockNode BuildDefaultTree() =>
        new DockSplitNode
        {
            Id = "root-left-split",
            Orientation = DockSplitOrientation.Horizontal,
            Ratio = 0.20,
            First = new DockLeafNode
            {
                Id = "leaf-explorer",
                PanelIds = [ExplorerPanelId],
                ActivePanelId = ExplorerPanelId
            },
            Second = new DockSplitNode
            {
                Id = "root-right-split",
                Orientation = DockSplitOrientation.Horizontal,
                Ratio = 0.78,
                First = new DockSplitNode
                {
                    Id = "center-bottom-split",
                    Orientation = DockSplitOrientation.Vertical,
                    Ratio = 0.76,
                    First = new DockLeafNode
                    {
                        Id = "leaf-workspace",
                        PanelIds = [WorkspacePanelId],
                        ActivePanelId = WorkspacePanelId
                    },
                    Second = new DockLeafNode
                    {
                        Id = "leaf-bottom",
                        PanelIds = [OutputPanelId, ErrorListPanelId, TerminalPanelId],
                        ActivePanelId = OutputPanelId
                    }
                },
                Second = new DockLeafNode
                {
                    Id = "leaf-properties",
                    PanelIds = [PropertiesPanelId],
                    ActivePanelId = PropertiesPanelId
                }
            }
        };

    private DockNode BuildTreeFromPanels()
    {
        var tree = BuildDefaultTree();
        foreach (var panel in _panels.Values)
        {
            if (panel.Zone != DockZone.Floating && FindLeafContaining(tree, panel.Id) is null)
            {
                tree = InsertPanelIntoZone(tree, panel.Id, panel.Zone);
            }
        }

        // Ujistíme se, že přesuny ze starého formátu dock-layout.json se promítnou do stromu.
        foreach (var panel in _panels.Values)
        {
            if (panel.Zone == DockZone.Floating)
            {
                tree = RemovePanelFromTree(tree, panel.Id) ?? new DockLeafNode();
            }
        }

        return tree;
    }

    private void EnsurePanelInTree(string panelId, DockZone zone)
    {
        if (FindLeafContaining(RootNode, panelId) is not null)
        {
            return;
        }

        RootNode = InsertPanelIntoZone(RootNode, panelId, zone);
    }

    private DockNode InsertPanelIntoZone(DockNode? root, string panelId, DockZone zone)
    {
        var anchor = zone switch
        {
            DockZone.Center => WorkspacePanelId,
            DockZone.Left => ExplorerPanelId,
            DockZone.Right => PropertiesPanelId,
            DockZone.Bottom => OutputPanelId,
            _ => WorkspacePanelId
        };

        var anchorLeaf = FindLeafContaining(root, anchor);
        if (anchorLeaf is not null)
        {
            if (!anchorLeaf.PanelIds.Contains(panelId, StringComparer.OrdinalIgnoreCase))
            {
                anchorLeaf.PanelIds.Add(panelId);
            }

            anchorLeaf.ActivePanelId = panelId;
            return root!;
        }

        return AddPanelAtRootEdge(root, panelId, zone);
    }

    private static DockNode AddPanelAtRootEdge(DockNode? root, string panelId, DockZone zone)
    {
        var leaf = new DockLeafNode { PanelIds = [panelId], ActivePanelId = panelId };
        if (root is null)
        {
            return leaf;
        }

        return zone switch
        {
            DockZone.Left => new DockSplitNode { Orientation = DockSplitOrientation.Horizontal, Ratio = 0.22, First = leaf, Second = root },
            DockZone.Right => new DockSplitNode { Orientation = DockSplitOrientation.Horizontal, Ratio = 0.78, First = root, Second = leaf },
            DockZone.Bottom => new DockSplitNode { Orientation = DockSplitOrientation.Vertical, Ratio = 0.75, First = root, Second = leaf },
            _ => AddToFirstLeaf(root, panelId)
        };
    }

    private static DockNode AddToFirstLeaf(DockNode root, string panelId)
    {
        var firstLeaf = FindFirstLeaf(root);
        if (firstLeaf is not null)
        {
            firstLeaf.PanelIds.Add(panelId);
            firstLeaf.ActivePanelId = panelId;
            return root;
        }

        return new DockLeafNode { PanelIds = [panelId], ActivePanelId = panelId };
    }

    private static DockLeafNode? FindFirstLeaf(DockNode? node) => node switch
    {
        DockLeafNode leaf => leaf,
        DockSplitNode split => FindFirstLeaf(split.First) ?? FindFirstLeaf(split.Second),
        _ => null
    };

    private static DockLeafNode? FindLeafContaining(DockNode? node, string panelId)
    {
        return node switch
        {
            DockLeafNode leaf => leaf.PanelIds.Contains(panelId, StringComparer.OrdinalIgnoreCase) ? leaf : null,
            DockSplitNode split => FindLeafContaining(split.First, panelId) ?? FindLeafContaining(split.Second, panelId),
            _ => null
        };
    }

    private static DockSplitNode? FindSplitById(DockNode? node, string splitNodeId)
    {
        if (node is not DockSplitNode split)
        {
            return null;
        }

        if (string.Equals(split.Id, splitNodeId, StringComparison.OrdinalIgnoreCase))
        {
            return split;
        }

        return FindSplitById(split.First, splitNodeId) ?? FindSplitById(split.Second, splitNodeId);
    }

    private static DockNode? RemovePanelFromTree(DockNode? node, string panelId)
    {
        switch (node)
        {
            case DockLeafNode leaf:
                var removed = leaf.PanelIds.RemoveAll(id => string.Equals(id, panelId, StringComparison.OrdinalIgnoreCase));
                if (removed > 0 && string.Equals(leaf.ActivePanelId, panelId, StringComparison.OrdinalIgnoreCase))
                {
                    leaf.ActivePanelId = leaf.PanelIds.FirstOrDefault();
                }

                return leaf.PanelIds.Count == 0 ? null : leaf;

            case DockSplitNode split:
                split.First = RemovePanelFromTree(split.First, panelId);
                split.Second = RemovePanelFromTree(split.Second, panelId);
                if (split.First is null)
                {
                    return split.Second;
                }

                if (split.Second is null)
                {
                    return split.First;
                }

                return split;

            default:
                return null;
        }
    }

    private static DockNode? ReplaceNode(DockNode? current, string targetNodeId, DockNode replacement)
    {
        if (current is null)
        {
            return null;
        }

        if (string.Equals(current.Id, targetNodeId, StringComparison.OrdinalIgnoreCase))
        {
            return replacement;
        }

        if (current is DockSplitNode split)
        {
            split.First = ReplaceNode(split.First, targetNodeId, replacement);
            split.Second = ReplaceNode(split.Second, targetNodeId, replacement);
        }

        return current;
    }

    private DockNode? SanitizeTree(DockNode? node)
    {
        switch (node)
        {
            case DockLeafNode leaf:
                leaf.PanelIds = leaf.PanelIds
                    .Where(id => _panels.ContainsKey(id) && !id.StartsWith(DocumentPanelPrefix, StringComparison.OrdinalIgnoreCase))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
                if (leaf.PanelIds.Count == 0)
                {
                    return null;
                }

                if (leaf.ActivePanelId is null || !leaf.PanelIds.Contains(leaf.ActivePanelId, StringComparer.OrdinalIgnoreCase))
                {
                    leaf.ActivePanelId = leaf.PanelIds[0];
                }

                return leaf;

            case DockSplitNode split:
                split.Ratio = double.IsFinite(split.Ratio)
                    ? Math.Clamp(split.Ratio, MinSplitRatio, MaxSplitRatio)
                    : 0.5;
                split.First = SanitizeTree(split.First);
                split.Second = SanitizeTree(split.Second);
                return split.First is null ? split.Second : split.Second is null ? split.First : split;

            default:
                return null;
        }
    }

    private static DockNode? CloneTreeWithoutDynamicPanels(DockNode? node)
    {
        switch (node)
        {
            case DockLeafNode leaf:
                var kept = leaf.PanelIds
                    .Where(id => !id.StartsWith(DocumentPanelPrefix, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                if (kept.Count == 0)
                {
                    return null;
                }

                var active = leaf.ActivePanelId is not null && kept.Contains(leaf.ActivePanelId, StringComparer.OrdinalIgnoreCase)
                    ? leaf.ActivePanelId
                    : kept[0];
                return new DockLeafNode { Id = leaf.Id, PanelIds = kept, ActivePanelId = active };

            case DockSplitNode split:
                var first = CloneTreeWithoutDynamicPanels(split.First);
                var second = CloneTreeWithoutDynamicPanels(split.Second);
                if (first is null)
                {
                    return second;
                }

                if (second is null)
                {
                    return first;
                }

                return new DockSplitNode
                {
                    Id = split.Id,
                    Orientation = split.Orientation,
                    Ratio = split.Ratio,
                    First = first,
                    Second = second
                };

            default:
                return null;
        }
    }

    private static DockZone MapDropToZone(DockDropPosition position) => position switch
    {
        DockDropPosition.Left => DockZone.Left,
        DockDropPosition.Right => DockZone.Right,
        DockDropPosition.Bottom => DockZone.Bottom,
        DockDropPosition.Top => DockZone.Center,
        _ => DockZone.Center
    };
}
