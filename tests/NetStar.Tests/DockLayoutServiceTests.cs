using NetStar.Core.Docking;
using Xunit;

namespace NetStar.Tests;

public sealed class DockLayoutServiceTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"netstar-dock-tests-{Guid.NewGuid():N}");
    private readonly string _storagePath;

    public DockLayoutServiceTests()
    {
        Directory.CreateDirectory(_tempDir);
        _storagePath = Path.Combine(_tempDir, "dock-layout.json");
    }

    [Fact]
    public void DefaultLayout_SeedsExpectedZones()
    {
        var service = new DockLayoutService(_storagePath);

        Assert.Equal(DockZone.Left, service.GetPanel(DockLayoutService.ExplorerPanelId)?.Zone);
        Assert.Equal(DockZone.Center, service.GetPanel(DockLayoutService.WorkspacePanelId)?.Zone);
        Assert.Equal(DockZone.Bottom, service.GetPanel(DockLayoutService.OutputPanelId)?.Zone);
        Assert.Equal(DockZone.Right, service.GetPanel(DockLayoutService.PropertiesPanelId)?.Zone);
    }

    [Fact]
    public void MovePanel_UpdatesZone_Persists_AndRaisesLayoutChanged()
    {
        var service = new DockLayoutService(_storagePath);
        var raised = false;
        service.LayoutChanged += (_, _) => raised = true;

        var moved = service.MovePanel(DockLayoutService.ExplorerPanelId, DockZone.Right);

        Assert.True(moved);
        Assert.True(raised);
        Assert.Equal(DockZone.Right, service.GetPanel(DockLayoutService.ExplorerPanelId)?.Zone);
        Assert.Equal(DockZone.Right, service.GetPanel(DockLayoutService.ExplorerPanelId)?.LastDockedZone);

        var reloaded = new DockLayoutService(_storagePath);
        Assert.Equal(DockZone.Right, reloaded.GetPanel(DockLayoutService.ExplorerPanelId)?.Zone);
    }

    [Fact]
    public void MovePanel_ToFloating_RemembersLastDockedZone()
    {
        var service = new DockLayoutService(_storagePath);

        service.MovePanel(DockLayoutService.OutputPanelId, DockZone.Floating);
        var panel = service.GetPanel(DockLayoutService.OutputPanelId);

        Assert.NotNull(panel);
        Assert.Equal(DockZone.Floating, panel.Zone);
        Assert.Equal(DockZone.Bottom, panel.LastDockedZone);
    }

    [Fact]
    public void SetPanelVisible_HidesAndShowsPanel_AndPersists()
    {
        var service = new DockLayoutService(_storagePath);

        Assert.True(service.SetPanelVisible(DockLayoutService.OutputPanelId, false));
        Assert.DoesNotContain(service.GetPanelsInZone(DockZone.Bottom), p => p.Id == DockLayoutService.OutputPanelId);

        var reloaded = new DockLayoutService(_storagePath);
        Assert.False(reloaded.GetPanel(DockLayoutService.OutputPanelId)?.IsVisible);

        Assert.True(reloaded.SetPanelVisible(DockLayoutService.OutputPanelId, true));
        Assert.Contains(reloaded.GetPanelsInZone(DockZone.Bottom), p => p.Id == DockLayoutService.OutputPanelId);
    }

    [Fact]
    public void SetZoneSize_ClampsToBounds()
    {
        var service = new DockLayoutService(_storagePath);

        service.SetZoneSize(DockZone.Left, 10);
        Assert.Equal(DockLayoutService.MinSideWidth, service.LeftWidth);

        service.SetZoneSize(DockZone.Right, 9999);
        Assert.Equal(DockLayoutService.MaxSideWidth, service.RightWidth);

        service.SetZoneSize(DockZone.Bottom, 5);
        Assert.Equal(DockLayoutService.MinBottomHeight, service.BottomHeight);
    }

    [Fact]
    public void ResetToDefault_RestoresDefaultPositions()
    {
        var service = new DockLayoutService(_storagePath);
        service.MovePanel(DockLayoutService.ExplorerPanelId, DockZone.Bottom);
        service.SetPanelVisible(DockLayoutService.OutputPanelId, false);

        service.ResetToDefault();

        Assert.Equal(DockZone.Left, service.GetPanel(DockLayoutService.ExplorerPanelId)?.Zone);
        Assert.True(service.GetPanel(DockLayoutService.OutputPanelId)?.IsVisible);
    }

    [Fact]
    public void CorruptLayoutFile_FallsBackToDefaults()
    {
        File.WriteAllText(_storagePath, "{ not valid json");

        var service = new DockLayoutService(_storagePath);

        Assert.Equal(DockZone.Left, service.GetPanel(DockLayoutService.ExplorerPanelId)?.Zone);
        Assert.Equal(DockZone.Center, service.GetPanel(DockLayoutService.WorkspacePanelId)?.Zone);
    }

    [Fact]
    public void DynamicDocumentPanel_CanBeDockedMovedRemoved_AndIsNotPersisted()
    {
        var service = new DockLayoutService(_storagePath);
        const string docPanelId = DockLayoutService.DocumentPanelPrefix + "abc123";

        service.AddOrMovePanel(docPanelId, "Program.cs", DockZone.Left, persist: false);
        Assert.Equal(DockZone.Left, service.GetPanel(docPanelId)?.Zone);

        service.MovePanel(docPanelId, DockZone.Right, persist: true);
        Assert.Equal(DockZone.Right, service.GetPanel(docPanelId)?.Zone);

        // Dynamické dokumentové panely se nemají ukládat do dock-layout.json.
        var reloaded = new DockLayoutService(_storagePath);
        Assert.Null(reloaded.GetPanel(docPanelId));

        Assert.True(service.RemovePanel(docPanelId, persist: false));
        Assert.Null(service.GetPanel(docPanelId));
    }

    [Fact]
    public void DockPanelRelative_SupportsRecursiveNestedSplitsAndPersistence()
    {
        var service = new DockLayoutService(_storagePath);

        // Split Terminal to the right of Output
        Assert.True(service.DockPanelRelative(DockLayoutService.TerminalPanelId, DockLayoutService.OutputPanelId, DockDropPosition.Right));
        // Split Properties below Terminal (nested inside the right half of the bottom split!)
        Assert.True(service.DockPanelRelative(DockLayoutService.PropertiesPanelId, DockLayoutService.TerminalPanelId, DockDropPosition.Bottom));

        var split = FindSplitContainingBoth(service.RootNode, DockLayoutService.TerminalPanelId, DockLayoutService.PropertiesPanelId);
        Assert.NotNull(split);
        Assert.Equal(DockSplitOrientation.Vertical, split.Orientation);

        // Persist custom ratio
        service.SetSplitRatio(split.Id, 0.35);

        // Reload from JSON and verify nested tree & ratio survived
        var reloaded = new DockLayoutService(_storagePath);
        var reloadedSplit = FindSplitContainingBoth(reloaded.RootNode, DockLayoutService.TerminalPanelId, DockLayoutService.PropertiesPanelId);
        Assert.NotNull(reloadedSplit);
        Assert.Equal(DockSplitOrientation.Vertical, reloadedSplit.Orientation);
        Assert.Equal(0.35, reloadedSplit.Ratio, precision: 3);
    }

    [Fact]
    public void DockPanelRelative_CenterGroupsIntoTabAndActivates()
    {
        var service = new DockLayoutService(_storagePath);

        Assert.True(service.DockPanelRelative(DockLayoutService.PropertiesPanelId, DockLayoutService.ExplorerPanelId, DockDropPosition.Center));

        var leaf = FindLeafContaining(service.RootNode, DockLayoutService.ExplorerPanelId);
        Assert.NotNull(leaf);
        Assert.Contains(DockLayoutService.PropertiesPanelId, leaf.PanelIds);
        Assert.Equal(DockLayoutService.PropertiesPanelId, leaf.ActivePanelId);
    }

    [Fact]
    public void LegacyFlatLayoutJson_MigratesToTreeGracefully()
    {
        const string legacyJson = """
            {
              "LeftWidth": 300,
              "RightWidth": 280,
              "BottomHeight": 200,
              "Panels": [
                { "Id": "explorer", "Title": "Solution Explorer", "Zone": 0, "IsVisible": true, "Order": 0, "LastDockedZone": 0 },
                { "Id": "workspace", "Title": "Editor", "Zone": 3, "IsVisible": true, "Order": 0, "LastDockedZone": 3 }
              ]
            }
            """;
        File.WriteAllText(_storagePath, legacyJson);

        var service = new DockLayoutService(_storagePath);

        Assert.NotNull(service.RootNode);
        Assert.NotNull(FindLeafContaining(service.RootNode, DockLayoutService.ExplorerPanelId));
        Assert.NotNull(FindLeafContaining(service.RootNode, DockLayoutService.WorkspacePanelId));
    }

    [Fact]
    public void UpdatePanelTitle_UpdatesTitleAndRaisesLayoutChanged()
    {
        var service = new DockLayoutService(_storagePath);
        service.AddOrMovePanel("doc:1", "TestData", DockZone.Right, persist: false);

        var changedCount = 0;
        service.LayoutChanged += (_, _) => changedCount++;

        Assert.True(service.UpdatePanelTitle("doc:1", "TestData.cs", persist: false));
        Assert.Equal("TestData.cs", service.GetPanel("doc:1")?.Title);
        Assert.Equal(1, changedCount);

        Assert.False(service.UpdatePanelTitle("doc:1", "TestData.cs", persist: false));
        Assert.Equal(1, changedCount);
    }

    private static DockLeafNode? FindLeafContaining(DockNode? node, string panelId) => node switch
    {
        DockLeafNode leaf => leaf.PanelIds.Contains(panelId, StringComparer.OrdinalIgnoreCase) ? leaf : null,
        DockSplitNode split => FindLeafContaining(split.First, panelId) ?? FindLeafContaining(split.Second, panelId),
        _ => null
    };

    private static DockSplitNode? FindSplitContainingBoth(DockNode? node, string a, string b)
    {
        if (node is not DockSplitNode split)
        {
            return null;
        }

        var inFirstA = FindLeafContaining(split.First, a) is not null;
        var inFirstB = FindLeafContaining(split.First, b) is not null;
        var inSecondA = FindLeafContaining(split.Second, a) is not null;
        var inSecondB = FindLeafContaining(split.Second, b) is not null;

        if ((inFirstA && inSecondB) || (inSecondA && inFirstB))
        {
            return split;
        }

        return FindSplitContainingBoth(split.First, a, b) ?? FindSplitContainingBoth(split.Second, a, b);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }
}
