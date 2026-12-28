using NetStar.Plugin.CSharp;
using Xunit;

namespace NetStar.Tests;

public sealed class CSharpWorkspaceServiceTests
{
    [Fact]
    public void ClearDocuments_ThenSyncProjectContextNull_AndResync_SucceedsWithRazorAndXamlStubs()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"netstar-ws-stubs-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            File.WriteAllText(
                Path.Combine(tempRoot, "DemoApp.csproj"),
                "<Project Sdk=\"Microsoft.NET.Sdk\"></Project>");

            File.WriteAllText(
                Path.Combine(tempRoot, "Counter.razor"),
                "<h1>Counter</h1>");

            File.WriteAllText(
                Path.Combine(tempRoot, "MainWindow.axaml"),
                """
                <Window xmlns="https://github.com/avaloniaui"
                        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                        x:Class="DemoApp.MainWindow">
                    <TextBlock x:Name="StatusText" />
                </Window>
                """);

            using var workspace = new CSharpWorkspaceService();

            // 1. Initial sync creates both generated stub documents.
            workspace.SyncProjectContext(tempRoot);
            var initialDocs = workspace.CurrentSolution.Projects.SelectMany(p => p.Documents).Select(d => d.Name).ToList();
            Assert.Contains("__NetStarRazorStubs.g.cs", initialDocs);
            Assert.Contains("__NetStarXamlStubs.g.cs", initialDocs);

            // 2. Simulate CSharpSolutionAnalyzer.Reset(): ClearDocuments() followed by SyncProjectContext(null).
            workspace.ClearDocuments();
            var clearedDocs = workspace.CurrentSolution.Projects.SelectMany(p => p.Documents).Select(d => d.Name).ToList();
            Assert.DoesNotContain("__NetStarRazorStubs.g.cs", clearedDocs);
            Assert.DoesNotContain("__NetStarXamlStubs.g.cs", clearedDocs);

            workspace.SyncProjectContext(null);

            // 3. Re-syncing a workspace with Razor and XAML files recreates both stub documents cleanly.
            workspace.SyncProjectContext(tempRoot);
            var resyncedDocs = workspace.CurrentSolution.Projects.SelectMany(p => p.Documents).Select(d => d.Name).ToList();
            Assert.Contains("__NetStarRazorStubs.g.cs", resyncedDocs);
            Assert.Contains("__NetStarXamlStubs.g.cs", resyncedDocs);
        }
        finally
        {
            try
            {
                Directory.Delete(tempRoot, recursive: true);
            }
            catch
            {
                // Ignore cleanup failures.
            }
        }
    }
}
