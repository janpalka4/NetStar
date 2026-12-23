using NetStar.Core.Commands;
using NetStar.Core.UI;
using NetStar.Plugin.DotNetProfiler;
using NetStar.Sdk;
using Xunit;

namespace NetStar.Tests;

public sealed class DotNetProfilerTests
{
    [Fact]
    public void CalculateCpuPercent_ComputesAccuratePercentageAndClamps()
    {
        var pct = DotNetProfilerService.CalculateCpuPercent(
            TimeSpan.FromMilliseconds(100),
            TimeSpan.FromMilliseconds(600),
            elapsedSeconds: 1.0,
            processorCount: 4);
        Assert.Equal(12.5, pct, precision: 2);

        Assert.Equal(0, DotNetProfilerService.CalculateCpuPercent(TimeSpan.Zero, TimeSpan.FromSeconds(1), 0, 4));
        Assert.Equal(100, DotNetProfilerService.CalculateCpuPercent(TimeSpan.Zero, TimeSpan.FromSeconds(10), 1, 2));
    }

    [Fact]
    public async Task DotNetProfilerPlugin_AutoShowsPanelOnStartAndAutoHidesOnStop()
    {
        var ui = new PluginUiService();
        var commands = new CommandService();
        var visibilityEvents = new List<PluginPanelVisibilityRequest>();
        ui.PanelVisibilityRequested += (_, req) => visibilityEvents.Add(req);

        var ctx = new TestPluginContext(commands, ui);
        var plugin = new DotNetProfilerPlugin();
        plugin.Initialize(ctx);

        var panel = Assert.Single(ui.Panels);
        Assert.Equal(DotNetProfilerPanelController.PanelId, panel.Id);
        Assert.False(panel.DefaultVisible);
        Assert.NotNull(commands.Find("profiler.start"));
        Assert.NotNull(commands.Find("profiler.attach"));
        Assert.NotNull(commands.Find("profiler.stop"));
        Assert.Equal(3, ui.MenuItems.Count);

        var startExecuted = await commands.ExecuteAsync("profiler.start");
        Assert.True(startExecuted);
        Assert.Contains(visibilityEvents, e => e.PanelId == DotNetProfilerPanelController.PanelId && e.IsVisible == true);

        await Task.Delay(650);

        var stopExecuted = await commands.ExecuteAsync("profiler.stop");
        Assert.True(stopExecuted);
        Assert.Equal(DotNetProfilerPanelController.PanelId, visibilityEvents[^1].PanelId);
        Assert.Equal(false, visibilityEvents[^1].IsVisible);

        plugin.Shutdown();
        Assert.Empty(ui.Panels);
        Assert.Empty(ui.MenuItems);
    }

    [Fact]
    public async Task DotNetProfilerPlugin_AutoShowsOnLaunchRunningAndHidesOnLaunchIdle()
    {
        var ui = new PluginUiService();
        var commands = new CommandService();
        var launchMonitor = new FakeLaunchMonitor();
        var visibilityEvents = new List<PluginPanelVisibilityRequest>();
        ui.PanelVisibilityRequested += (_, req) => visibilityEvents.Add(req);

        var ctx = new TestPluginContext(commands, ui, launchMonitor);
        var plugin = new DotNetProfilerPlugin();
        plugin.Initialize(ctx);

        launchMonitor.RaiseState(LaunchState.Running);
        Assert.Contains(visibilityEvents, e => e.PanelId == DotNetProfilerPanelController.PanelId && e.IsVisible == true);

        await Task.Delay(150);

        launchMonitor.RaiseState(LaunchState.Idle);
        await Task.Delay(250);
        Assert.Contains(visibilityEvents, e => e.PanelId == DotNetProfilerPanelController.PanelId && e.IsVisible == false);

        plugin.Shutdown();
    }

    [Fact]
    public void PluginUiService_RaisesSparklineUpdateEvents()
    {
        var ui = new PluginUiService();
        PluginPanelSparklineUpdate? updated = null;
        ui.PanelSparklineUpdated += (_, u) => updated = u;

        var handle = ui.RegisterPanel(new UiPanelDescriptor(
            "chart.test",
            "Charts",
            UiDockZone.Bottom,
            DefaultVisible: true,
            _ => new UiSparkline([1, 2, 3], UiColorToken.SyntaxMethod, Key: "cpu")));

        handle.UpdateSparkline("cpu", [10, 20, 15], maxValue: 50);
        Assert.NotNull(updated);
        Assert.Equal("cpu", updated!.Key);
        Assert.Equal(3, updated.Values.Count);
        Assert.Equal(50, updated.MaxValue);
    }

    private sealed class FakeLaunchMonitor : ILaunchMonitor
    {
        public LaunchState State { get; private set; } = LaunchState.Idle;
        public LaunchProfile? SelectedProfile => null;
        public event EventHandler<LaunchState>? StateChanged;

        public void RaiseState(LaunchState state)
        {
            State = state;
            StateChanged?.Invoke(this, state);
        }
    }

    private sealed class TestPluginContext(
        ICommandService commands,
        IUiService ui,
        ILaunchMonitor? launch = null) : IPluginContext
    {
        public ICommandService Commands { get; } = commands;
        public IPluginCache Cache { get; } = new NullPluginCache();
        public IUiService? Ui { get; } = ui;
        public ILaunchMonitor? Launch { get; } = launch;

        public void RegisterLanguageProvider(ILanguageProvider provider) { }
        public void RegisterExplorerProvider(IExplorerProvider provider) { }
    }

    private sealed class NullPluginCache : IPluginCache
    {
        public string CacheDirectory => Path.GetTempPath();
        public Task WriteAsync(string key, ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<byte[]?> ReadAsync(string key, CancellationToken cancellationToken = default) => Task.FromResult<byte[]?>(null);
        public Task ClearAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
