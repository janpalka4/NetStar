using NetStar.Core.Commands;
using NetStar.Core.Editor;
using NetStar.Core.UI;
using NetStar.Plugin.GitUtils;
using NetStar.Sdk;
using Xunit;

namespace NetStar.Tests;

public sealed class PluginUiTests
{
    [Fact]
    public void PluginUiService_RegistersUpdatesAndUnregistersPanels()
    {
        var ui = new PluginUiService();
        UiPanelDescriptor? registered = null;
        PluginPanelVisibilityRequest? lastVisibility = null;
        PluginPanelTextUpdate? lastText = null;
        PluginPanelEnabledUpdate? lastEnabled = null;
        PluginPanelChildrenUpdate? lastChildren = null;
        PluginPanelContentUpdate? lastContent = null;
        string? unregisteredId = null;

        ui.PanelRegistered += (_, d) => registered = d;
        ui.PanelVisibilityRequested += (_, r) => lastVisibility = r;
        ui.PanelElementTextUpdated += (_, t) => lastText = t;
        ui.PanelElementEnabledUpdated += (_, e) => lastEnabled = e;
        ui.PanelContainerChildrenReplaced += (_, c) => lastChildren = c;
        ui.PanelContentUpdated += (_, u) => lastContent = u;
        ui.PanelUnregistered += (_, id) => unregisteredId = id;

        var handle = ui.RegisterPanel(new UiPanelDescriptor(
            "test.panel",
            "Test Panel",
            UiDockZone.Right,
            DefaultVisible: true,
            _ => new UiText("initial", Key: "label")));

        Assert.NotNull(registered);
        Assert.Single(ui.Panels);

        handle.Show();
        Assert.Equal(true, lastVisibility?.IsVisible);

        handle.Hide();
        Assert.Equal(false, lastVisibility?.IsVisible);

        handle.Toggle();
        Assert.Null(lastVisibility?.IsVisible);

        handle.SetText("label", "updated", UiColorToken.SyntaxString);
        Assert.Equal("label", lastText?.Key);
        Assert.Equal("updated", lastText?.Value);
        Assert.Equal(UiColorToken.SyntaxString, lastText?.Color);

        handle.SetEnabled("btn", false);
        Assert.Equal("btn", lastEnabled?.Key);
        Assert.False(lastEnabled?.IsEnabled);

        handle.ReplaceChildren("list", [new UiText("row 1")]);
        Assert.Equal("list", lastChildren?.Key);
        Assert.Single(lastChildren!.Children);

        handle.Refresh();
        Assert.IsType<UiText>(lastContent?.Content);

        ui.UnregisterPanel("test.panel");
        Assert.Equal("test.panel", unregisteredId);
        Assert.Empty(ui.Panels);
    }

    [Fact]
    public async Task PluginUiService_HandlesMenuItemsStatusOpenFileAndMessages()
    {
        var ui = new PluginUiService();
        string? status = null;
        PluginOpenFileRequest? openReq = null;
        var messageShown = false;

        ui.StatusMessagePosted += (_, s) => status = s;
        ui.OpenFileRequested += (_, r) => openReq = r;
        ui.MessageRequested += (_, req) =>
        {
            messageShown = req.Title == "Hello" && req.Message == "World";
            req.Completion.TrySetResult();
        };

        var clicked = false;
        ui.RegisterMenuItem(new UiMenuItemRegistration(
            "test.menu",
            "View",
            "Test Item",
            () =>
            {
                clicked = true;
                return Task.CompletedTask;
            }));

        Assert.Single(ui.MenuItems);
        await ui.MenuItems[0].OnClick();
        Assert.True(clicked);

        ui.SetStatusMessage("Ready");
        Assert.Equal("Ready", status);

        await ui.OpenFileAsync("/tmp/demo.cs", 42);
        Assert.Equal("/tmp/demo.cs", openReq?.FilePath);
        Assert.Equal(42, openReq?.Line);

        await ui.ShowMessageAsync("Hello", "World");
        Assert.True(messageShown);

        ui.UnregisterMenuItem("test.menu");
        Assert.Empty(ui.MenuItems);
    }

    [Fact]
    public void GitUtilsPlugin_RegistersStandalonePanelMenuAndCommands_AndCleansUpOnShutdown()
    {
        var ui = new PluginUiService();
        var commands = new CommandService();
        var ctx = new TestPluginContext(commands, ui);

        var plugin = new GitUtilsPlugin();
        plugin.Initialize(ctx);

        Assert.Contains(ui.Panels, p => p.Id == GitToolPanelController.PanelId && p.Title == "Git");
        Assert.Contains(ui.MenuItems, m => m.Id == GitToolPanelController.MenuItemId && m.MenuPath == "View");
        Assert.NotNull(commands.Find("git.togglePanel"));
        Assert.NotNull(commands.Find("git.refresh"));
        Assert.NotNull(commands.Find("git.stageAll"));
        Assert.NotNull(commands.Find("git.unstageAll"));
        Assert.NotNull(commands.Find("git.fetch"));
        Assert.NotNull(commands.Find("git.pull"));
        Assert.NotNull(commands.Find("git.push"));
        Assert.NotNull(commands.Find("git.stash"));
        Assert.NotNull(commands.Find("git.stashPop"));
        Assert.NotNull(commands.Find("git.branch.create"));
        Assert.Equal(7, ui.ContextMenuItems.Count);
        Assert.Contains(ui.ContextMenuItems, c => c.Header == "Add to VCS" && c.Group == "Git");
        Assert.Contains(ui.ContextMenuItems, c => c.Header == "Show Diff" && c.Group == "Git");
        Assert.Equal(2, ctx.LanguageProviders.Count);

        var handle = ui.GetPanelHandle(GitToolPanelController.PanelId)!;
        var descriptor = Assert.Single(ui.Panels);
        var root = descriptor.ContentFactory(handle);
        Assert.IsType<UiGrid>(root);

        plugin.Shutdown();
        Assert.Empty(ui.Panels);
        Assert.Empty(ui.MenuItems);
        Assert.Empty(ui.ContextMenuItems);
    }

    [Fact]
    public void GitToolPanelController_ParsesLogOutput()
    {
        const string log = "abc1234\tInitial commit\tAlice\ndef5678\tAdd UI\tBob\n";
        var parsed = GitToolPanelController.ParseLog(log);

        Assert.Equal(2, parsed.Count);
        Assert.Equal(("abc1234", "Initial commit", "Alice"), parsed[0]);
        Assert.Equal(("def5678", "Add UI", "Bob"), parsed[1]);
    }

    [Fact]
    public async Task PluginUiService_HandlesConfirmOpenTextDocumentAndClipboard()
    {
        var ui = new PluginUiService();
        PluginOpenTextDocumentRequest? openDoc = null;
        string? copied = null;

        ui.ConfirmRequested += (_, req) => req.Completion.TrySetResult(req.ConfirmLabel == "Add");
        ui.OpenTextDocumentRequested += (_, req) => openDoc = req;
        ui.ClipboardTextRequested += (_, req) =>
        {
            copied = req.Text;
            req.Completion.TrySetResult();
        };

        var confirmed = await ui.ShowConfirmAsync("Add?", "Add file?", "Add", "Skip");
        Assert.True(confirmed);

        await ui.OpenTextDocumentAsync("file.diff", "+line", "diff");
        Assert.Equal("file.diff", openDoc?.Title);
        Assert.Equal("diff", openDoc?.LanguageId);

        await ui.SetClipboardTextAsync("src/Program.cs");
        Assert.Equal("src/Program.cs", copied);
    }

    [Fact]
    public async Task GitToolPanelController_StrictlyRespectsGitIgnoreAndChanges()
    {
        var tempRepo = Path.Combine(Path.GetTempPath(), $"netstar_git_ignore_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRepo);
        try
        {
            using (var init = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = "git",
                ArgumentList = { "init" },
                WorkingDirectory = tempRepo,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            }))
            {
                await init!.WaitForExitAsync();
            }

            var binFile = Path.Combine(tempRepo, "bin", "keep.txt");
            Directory.CreateDirectory(Path.GetDirectoryName(binFile)!);
            await File.WriteAllTextAsync(binFile, "hello");

            // Not in .gitignore yet -> must NOT be ignored even though folder is named 'bin'.
            Assert.False(await GitToolPanelController.IsIgnoredByGitAsync(tempRepo, binFile));

            // Add bin/ to .gitignore -> must now be ignored.
            var gitIgnore = Path.Combine(tempRepo, ".gitignore");
            await File.WriteAllTextAsync(gitIgnore, "bin/\n");
            Assert.True(GitToolPanelController.IsGitIgnoreFile(gitIgnore));
            Assert.True(await GitToolPanelController.IsIgnoredByGitAsync(tempRepo, binFile));

            // Remove bin/ from .gitignore -> must immediately stop being ignored.
            await File.WriteAllTextAsync(gitIgnore, "logs/\n");
            Assert.False(await GitToolPanelController.IsIgnoredByGitAsync(tempRepo, binFile));
        }
        finally
        {
            try { Directory.Delete(tempRepo, recursive: true); } catch { }
        }
    }

    [Fact]
    public void GitDiffSyntaxHighlighter_HighlightsUnifiedDiffAndDetectsFormat()
    {
        Assert.Equal("diff", FileFormatDetector.DetectFormat("/repo/changes.diff"));
        Assert.Equal("diff", FileFormatDetector.DetectFormat("/repo/fix.patch"));

        const string diff = """
            diff --git a/Program.cs b/Program.cs
            index 1111111..2222222 100644
            --- a/Program.cs
            +++ b/Program.cs
            @@ -1,3 +1,3 @@ static void Main()
             unchanged
            -old line
            +new line
            """;

        var doc = new TextDocument(diff, "Program.cs.diff", "diff");
        var spans = new GitDiffSyntaxHighlighter().GetSyntaxHighlights(doc);

        Assert.Contains(spans, s => s.Classification == HighlightClassifications.Keyword && diff.Substring(s.Start, s.Length).StartsWith("diff --git "));
        Assert.Contains(spans, s => s.Classification == HighlightClassifications.Tag && diff.Substring(s.Start, s.Length) == "--- a/Program.cs");
        Assert.Contains(spans, s => s.Classification == HighlightClassifications.Tag && diff.Substring(s.Start, s.Length) == "+++ b/Program.cs");
        Assert.Contains(spans, s => s.Classification == HighlightClassifications.Method && diff.Substring(s.Start, s.Length) == "@@ -1,3 +1,3 @@");
        Assert.Contains(spans, s => s.Classification == HighlightClassifications.String && diff.Substring(s.Start, s.Length) == "+new line");
        Assert.Contains(spans, s => s.Classification == "diagnostic.error" && diff.Substring(s.Start, s.Length) == "-old line");
        Assert.DoesNotContain(spans, s => diff.Substring(s.Start, s.Length).Contains("unchanged"));
    }

    [Fact]
    public async Task GitToolPanelController_ParsesBranchesAndPromptDialogWorks()
    {
        const string branchOutput = """
            *	main	abc1234
             	feature/ui	def5678
             	origin/HEAD	abc1234
             	origin/main	abc1234
            """;

        var branches = GitToolPanelController.ParseBranches(branchOutput);
        Assert.Equal(3, branches.Count);
        Assert.Equal("main", branches[0].Name);
        Assert.True(branches[0].IsCurrent);
        Assert.False(branches[0].IsRemote);
        Assert.Equal("feature/ui", branches[1].Name);
        Assert.False(branches[1].IsCurrent);
        Assert.False(branches[1].IsRemote);
        Assert.Equal("origin/main", branches[2].Name);
        Assert.True(branches[2].IsRemote);

        var ui = new PluginUiService();
        ui.PromptRequested += (_, req) => req.Completion.TrySetResult("feature/test");
        var entered = await ui.ShowPromptAsync("Create Branch", "Branch name:");
        Assert.Equal("feature/test", entered);
    }

    [Fact]
    public async Task GitToolPanelController_ShowCommitChangesOpensHighlightedDiff()
    {
        var tempRepo = Path.Combine(Path.GetTempPath(), $"netstar_git_show_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRepo);
        try
        {
            async Task<string> RunGit(params string[] args)
            {
                using var p = new System.Diagnostics.Process
                {
                    StartInfo = new System.Diagnostics.ProcessStartInfo
                    {
                        FileName = "git",
                        WorkingDirectory = tempRepo,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        UseShellExecute = false
                    }
                };
                foreach (var a in args) p.StartInfo.ArgumentList.Add(a);
                p.Start();
                var outText = await p.StandardOutput.ReadToEndAsync();
                await p.WaitForExitAsync();
                return outText.Trim();
            }

            await RunGit("init");
            await RunGit("config", "user.email", "test@example.com");
            await RunGit("config", "user.name", "Tester");
            await File.WriteAllTextAsync(Path.Combine(tempRepo, "hello.txt"), "hello world\n");
            await RunGit("add", "hello.txt");
            await RunGit("commit", "-m", "Add hello");
            var hash = await RunGit("rev-parse", "--short", "HEAD");

            var ui = new PluginUiService();
            PluginOpenTextDocumentRequest? opened = null;
            ui.OpenTextDocumentRequested += (_, req) => opened = req;

            using var controller = new GitToolPanelController(ui, null);
            controller.SetRootPath(tempRepo);
            await controller.ShowCommitChangesAsync(hash);

            Assert.NotNull(opened);
            Assert.Equal($"commit-{hash}.diff", opened!.Title);
            Assert.Equal("diff", opened.LanguageId);
            Assert.Contains("+hello world", opened.Content);
        }
        finally
        {
            try { Directory.Delete(tempRepo, recursive: true); } catch { }
        }
    }

    [Fact]
    public void GitToolPanelController_ParsesPorcelainStatus()
    {
        const string sample = " M src/Program.cs\nA  README.md\n?? temp.txt\n";
        var parsed = GitToolPanelController.ParseStatus(sample);

        Assert.Equal(3, parsed.Count);
        Assert.Equal((" M", "src/Program.cs"), parsed[0]);
        Assert.Equal(("A ", "README.md"), parsed[1]);
        Assert.Equal(("??", "temp.txt"), parsed[2]);
    }

    private sealed class TestPluginContext(ICommandService commands, IUiService ui) : IPluginContext
    {
        public ICommandService Commands { get; } = commands;
        public IPluginCache Cache { get; } = new NullPluginCache();
        public IUiService? Ui { get; } = ui;
        public List<ILanguageProvider> LanguageProviders { get; } = [];

        public void RegisterLanguageProvider(ILanguageProvider provider) => LanguageProviders.Add(provider);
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
