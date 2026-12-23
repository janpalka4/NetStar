using NetStar.Core.Editor;
using NetStar.Core.Settings;
using NetStar.Core.Workspace;
using NetStar.Plugin.CSharp;
using NetStar.Plugin.GitUtils;
using Xunit;

namespace NetStar.Tests;

public sealed class IdeWave4FeaturesTests : IDisposable
{
    private readonly string _tempDir;

    public IdeWave4FeaturesTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"netstar_w4_tests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch
        {
            // Ignore cleanup errors.
        }
    }

    [Fact]
    public void KeybindingService_PresetsOverridesAndConflictDetection()
    {
        var svc = new KeybindingService();
        Assert.Equal("Ctrl+R, Ctrl+R", svc.GetGesture("refactor.rename"));

        svc.ApplyPreset(KeybindingPreset.Rider);
        Assert.Equal("Shift+F6", svc.GetGesture("refactor.rename"));

        svc.SetBinding("custom.cmd", "Shift+F6");
        var conflicts = svc.DetectConflicts();
        Assert.Single(conflicts);
        Assert.Contains("refactor.rename", conflicts[0].CommandIds);
        Assert.Contains("custom.cmd", conflicts[0].CommandIds);

        var file = Path.Combine(_tempDir, "keybindings.json");
        svc.SaveToFile(file);

        var reloaded = new KeybindingService();
        reloaded.ApplyPreset(KeybindingPreset.VsCode);
        reloaded.LoadOverridesFromFile(file);
        Assert.Equal("Shift+F6", reloaded.GetGesture("refactor.rename"));
    }

    [Fact]
    public void DiffHunkBuilder_BuildsAndAppliesSelectedHunksOnly()
    {
        const string before = "line1\noldA\nline3\nline4\noldB\nline6";
        const string after = "line1\nnewA\nline3\nline4\nnewB\nline6";

        var hunks = DiffHunkBuilder.BuildHunks(before, after);
        Assert.Equal(2, hunks.Count);

        var onlyFirst = DiffHunkBuilder.ApplyAcceptedHunks(before, hunks, new HashSet<int> { 0 });
        Assert.Contains("newA", onlyFirst);
        Assert.Contains("oldB", onlyFirst);
        Assert.DoesNotContain("newB", onlyFirst);
    }

    [Fact]
    public void MultiCursorState_InsertsAtAllCaretsAndFindsNext()
    {
        var doc = new TextDocument("var a = 1;\nvar b = 2;", "test.cs");
        var mc = new MultiCursorState();
        mc.AddCaret(doc.GetText().IndexOf("b =", StringComparison.Ordinal));

        var primary = doc.GetText().IndexOf("a =", StringComparison.Ordinal);
        var updatedPrimary = mc.InsertAtAllCarets(doc, primary, "_");

        Assert.Equal("var _a = 1;\nvar _b = 2;", doc.GetText());
        Assert.Equal(primary + 1, updatedPrimary);

        var next = mc.FindNextOccurrence(doc.GetText(), "var", 2);
        Assert.Equal(12, next);
    }

    [Fact]
    public void MultiCursorState_BackspaceAndDeleteAtAllCarets()
    {
        var doc = new TextDocument("var _a = 1;\nvar _b = 2;", "test.cs");
        var mc = new MultiCursorState();
        var posB = doc.GetText().IndexOf("_b", StringComparison.Ordinal) + 1;
        mc.AddCaret(posB);
        var primary = doc.GetText().IndexOf("_a", StringComparison.Ordinal) + 1;

        var afterBack = mc.BackspaceAtAllCarets(doc, primary);
        Assert.Equal("var a = 1;\nvar b = 2;", doc.GetText());
        Assert.Equal(primary - 1, afterBack);

        var mc2 = new MultiCursorState();
        mc2.AddCaret(doc.GetText().IndexOf("b =", StringComparison.Ordinal));
        mc2.DeleteAtAllCarets(doc, doc.GetText().IndexOf("a =", StringComparison.Ordinal));
        Assert.Equal("var  = 1;\nvar  = 2;", doc.GetText());
    }

    [Fact]
    public void CodeFoldingService_DetectsUsingsRegionsCommentsAndBraces()
    {
        const string code = """
            using System;
            using System.Text;

            #region Helpers
            /*
             * multi
             */
            public class Demo
            {
                public void Run()
                {
                }
            }
            #endregion
            """;

        var regions = CodeFoldingService.ComputeRegions(code);
        Assert.Contains(regions, r => r.Kind == FoldingRegionKind.Usings);
        Assert.Contains(regions, r => r.Kind == FoldingRegionKind.Region && r.Placeholder == "Helpers");
        Assert.Contains(regions, r => r.Kind == FoldingRegionKind.Comment);
        Assert.Contains(regions, r => r.Kind == FoldingRegionKind.Braces);
    }

    [Fact]
    public async Task LocalHistoryService_SavesListsAndPrunesSnapshots()
    {
        var history = new LocalHistoryService(_tempDir, maxSnapshotsPerFile: 2);
        var file = Path.Combine(_tempDir, "MyFile.cs");

        await history.SaveSnapshotAsync(file, "v1");
        await Task.Delay(15);
        await history.SaveSnapshotAsync(file, "v2");
        await Task.Delay(15);
        await history.SaveSnapshotAsync(file, "v3");

        var entries = history.GetSnapshots(file);
        Assert.Equal(2, entries.Count);
        Assert.Equal("v3", await history.ReadSnapshotAsync(entries[0]));
        Assert.Equal("v2", await history.ReadSnapshotAsync(entries[1]));
    }

    [Fact]
    public void GitBlameAndConflictHelper_ParsesBlameAndResolvesConflicts()
    {
        const string blameOutput = """
            abcdef1234567890 1 1 1
            author Jan Novák
            summary Initial commit
            """;
        var blame = GitBlameAndConflictHelper.ParsePorcelainBlame(blameOutput);
        Assert.NotNull(blame);
        Assert.Equal("abcdef1", blame!.CommitHash);
        Assert.Equal("Jan Novák", blame.Author);
        Assert.Equal("Initial commit", blame.Summary);

        const string conflicted = """
            before
            <<<<<<< HEAD
            ours
            =======
            theirs
            >>>>>>> feature
            after
            """;
        var conflicts = GitBlameAndConflictHelper.DetectMergeConflicts(conflicted);
        var c = Assert.Single(conflicts);
        Assert.Contains("ours", GitBlameAndConflictHelper.ResolveConflict(conflicted, c, MergeConflictResolution.AcceptCurrent));
        Assert.Contains("theirs", GitBlameAndConflictHelper.ResolveConflict(conflicted, c, MergeConflictResolution.AcceptIncoming));
        var both = GitBlameAndConflictHelper.ResolveConflict(conflicted, c, MergeConflictResolution.AcceptBoth);
        Assert.Contains("ours", both);
        Assert.Contains("theirs", both);
    }

    [Fact]
    public void NuGetCliService_ParsesPackageList()
    {
        const string output = """
            Project 'Demo' has the following package references
               [net11.0]:
               Top-level Package      Requested   Resolved
               > Newtonsoft.Json      13.0.3      13.0.3
               > Serilog              4.0.0       4.0.1
            """;

        var pkgs = NuGetCliService.ParsePackageList(output);
        Assert.Equal(2, pkgs.Count);
        Assert.Equal("Newtonsoft.Json", pkgs[0].Id);
        Assert.Equal("4.0.1", pkgs[1].ResolvedVersion);
    }

    [Fact]
    public void NamespaceHelper_CreateMoveFileNamespacePlan_UpdatesFileAndUsings()
    {
        var projDir = Path.Combine(_tempDir, "MoveApp");
        var oldDir = Path.Combine(projDir, "OldFolder");
        var newDir = Path.Combine(projDir, "NewFolder");
        Directory.CreateDirectory(oldDir);
        Directory.CreateDirectory(newDir);
        File.WriteAllText(Path.Combine(projDir, "MoveApp.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup></Project>");

        var oldPath = Path.Combine(oldDir, "Svc.cs");
        var newPath = Path.Combine(newDir, "Svc.cs");
        var consumerPath = Path.Combine(projDir, "Consumer.cs");

        const string svcCode = "namespace MoveApp.OldFolder;\npublic class Svc { }";
        const string consumerCode = "using MoveApp.OldFolder;\npublic class Consumer { Svc _s = new(); }";
        File.WriteAllText(newPath, svcCode);
        File.WriteAllText(consumerPath, consumerCode);

        var plan = CSharpNamespaceHelper.CreateMoveFileNamespacePlan(oldPath, newPath, [newPath, consumerPath]);
        var svcEdit = Assert.Single(plan, p => p.FilePath == newPath);
        Assert.Contains("namespace MoveApp.NewFolder;", CSharpNamespaceHelper.ApplyEdits(svcCode, svcEdit.Edits));

        var consumerEdit = Assert.Single(plan, p => p.FilePath == consumerPath);
        Assert.Contains("using MoveApp.NewFolder;", CSharpNamespaceHelper.ApplyEdits(consumerCode, consumerEdit.Edits));
    }

    [Fact]
    public void KeybindingService_MatchCommandAndChordPrefix_WorkDynamically()
    {
        var svc = new KeybindingService();
        Assert.True(svc.IsChordPrefix("Ctrl+R"));
        Assert.Equal("refactor.rename", svc.MatchCommand("Ctrl+R, Ctrl+R"));
        Assert.Equal("editor.quickActions", svc.MatchCommand("Ctrl+."));

        svc.ApplyPreset(KeybindingPreset.Rider);
        Assert.False(svc.IsChordPrefix("Ctrl+R"));
        Assert.Equal("refactor.rename", svc.MatchCommand("Shift+F6"));
    }

    [Fact]
    public async Task HierarchyRefactoring_CrossFilePullMemberUp_UpdatesBothFiles()
    {
        var projDir = Path.Combine(_tempDir, "PullApp");
        Directory.CreateDirectory(projDir);
        File.WriteAllText(Path.Combine(projDir, "PullApp.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup></Project>");

        var basePath = Path.Combine(projDir, "BaseEntity.cs");
        var childPath = Path.Combine(projDir, "Order.cs");
        const string baseCode = "namespace PullApp;\npublic class BaseEntity\n{\n}";
        const string childCode = "namespace PullApp;\npublic class Order : BaseEntity\n{\n    public int Id { get; set; }\n}";
        File.WriteAllText(basePath, baseCode);
        File.WriteAllText(childPath, childCode);

        using var workspace = new CSharpWorkspaceService();
        workspace.SyncProjectContext(_tempDir);
        workspace.SyncFileFromDisk(basePath, baseCode);
        workspace.SyncFileFromDisk(childPath, childCode);

        var provider = new CSharpCodeActionProvider(workspace);
        var doc = new TextDocument(childCode, childPath, "csharp");
        var actions = await provider.GetCodeActionsAsync(doc, childCode.IndexOf("Id", StringComparison.Ordinal) + 1, CancellationToken.None);

        var pullUp = Assert.Single(actions, a => a.Title == "Pull member 'Id' up to 'BaseEntity'");
        Assert.NotNull(pullUp.AdditionalFileEdits);
        var baseEdit = Assert.Single(pullUp.AdditionalFileEdits!, fe => fe.FilePath == basePath);
        Assert.Contains("public int Id { get; set; }", CSharpNamespaceHelper.ApplyEdits(baseCode, baseEdit.Edits));
        Assert.DoesNotContain("public int Id", CSharpNamespaceHelper.ApplyEdits(childCode, pullUp.Edits));
    }

    [Fact]
    public void MultiCursorState_RevertsAllCaretsInSingleUndoStep()
    {
        var doc = new TextDocument("var a = 1;\nvar b = 2;", "test.cs");
        var mc = new MultiCursorState();
        mc.AddCaret(doc.GetText().IndexOf("b =", StringComparison.Ordinal));
        var primary = doc.GetText().IndexOf("a =", StringComparison.Ordinal);

        mc.InsertAtAllCarets(doc, primary, "_");
        Assert.Equal("var _a = 1;\nvar _b = 2;", doc.GetText());

        Assert.True(doc.Undo(out _));
        Assert.Equal("var a = 1;\nvar b = 2;", doc.GetText());

        Assert.True(doc.Redo(out _));
        Assert.Equal("var _a = 1;\nvar _b = 2;", doc.GetText());
    }
}
