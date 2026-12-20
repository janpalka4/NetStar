using NetStar.Core.Debug;
using NetStar.Sdk;
using Xunit;

namespace NetStar.Tests;

public sealed class BreakpointStoreTests : IDisposable
{
    private readonly string _tempDir;

    public BreakpointStoreTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"netstar-bp-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public void ToggleBreakpoint_AddsAndRemovesBreakpoint()
    {
        var store = new BreakpointStore();
        var file = Path.Combine(_tempDir, "Program.cs");

        var added = store.ToggleBreakpoint(file, 10);
        Assert.NotNull(added);
        Assert.Single(store.GetForFile(file));
        Assert.True(store.GetForFile(file)[0].Enabled);

        var removed = store.ToggleBreakpoint(file, 10);
        Assert.Null(removed);
        Assert.Empty(store.GetForFile(file));
    }

    [Fact]
    public void AdjustLinesForEdit_ShiftsOrRemovesBreakpointsCorrectly()
    {
        var store = new BreakpointStore();
        var file = Path.Combine(_tempDir, "Sample.cs");

        store.ToggleBreakpoint(file, 5);
        store.ToggleBreakpoint(file, 10);
        store.ToggleBreakpoint(file, 20);

        // Insert 3 lines at line 8 -> line 5 stays, 10 -> 13, 20 -> 23
        store.AdjustLinesForEdit(file, editStartLine: 8, lineDelta: 3);
        Assert.Equal([5, 13, 23], store.GetForFile(file).Select(b => b.Line).ToArray());

        // Delete 2 lines starting at line 12 (lines 12 and 13) -> removes bp at 13, shifts 23 -> 21
        store.AdjustLinesForEdit(file, editStartLine: 12, lineDelta: -2);
        Assert.Equal([5, 21], store.GetForFile(file).Select(b => b.Line).ToArray());
    }

    [Fact]
    public void Persistence_SavesAndReloadsBreakpointsFunctionsAndFilters()
    {
        var file = Path.Combine(_tempDir, "App.cs");
        var store1 = new BreakpointStore();
        store1.LoadForWorkspace(_tempDir);

        store1.AddOrUpdateBreakpoint(new BreakpointSpec
        {
            FilePath = file,
            Line = 15,
            Condition = "count > 3",
            LogMessage = "hit {count}",
            Enabled = true
        });
        store1.AddOrUpdateFunctionBreakpoint(new FunctionBreakpointSpec
        {
            Name = "MyApp.Program.Main",
            Enabled = true
        });
        store1.SetExceptionFilterEnabled("user-unhandled", true);

        var store2 = new BreakpointStore();
        store2.LoadForWorkspace(_tempDir);

        var bps = store2.GetForFile(file);
        Assert.Single(bps);
        Assert.Equal(15, bps[0].Line);
        Assert.Equal("count > 3", bps[0].Condition);
        Assert.True(bps[0].IsConditional);
        Assert.True(bps[0].IsLogpoint);

        Assert.Single(store2.AllFunctionBreakpoints);
        Assert.Equal("MyApp.Program.Main", store2.AllFunctionBreakpoints[0].Name);

        Assert.Contains("user-unhandled", store2.EnabledExceptionFilters);
    }

    [Fact]
    public void ToggleEnabledAt_FlipsEnabledFlag()
    {
        var store = new BreakpointStore();
        var file = Path.Combine(_tempDir, "Toggle.cs");
        store.ToggleBreakpoint(file, 7);

        Assert.True(store.ToggleEnabledAt(file, 7));
        Assert.False(store.GetForFile(file)[0].Enabled);

        Assert.True(store.ToggleEnabledAt(file, 7));
        Assert.True(store.GetForFile(file)[0].Enabled);
    }

    [Fact]
    public void ClearAllBreakpoints_RemovesLineAndFunctionBreakpoints()
    {
        var store = new BreakpointStore();
        store.ToggleBreakpoint(Path.Combine(_tempDir, "A.cs"), 1);
        store.AddOrUpdateFunctionBreakpoint(new FunctionBreakpointSpec { Name = "Foo.Bar" });

        store.ClearAllBreakpoints();

        Assert.Empty(store.AllBreakpoints);
        Assert.Empty(store.AllFunctionBreakpoints);
    }
}
