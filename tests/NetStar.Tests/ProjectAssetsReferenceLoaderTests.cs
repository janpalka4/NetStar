using NetStar.Core.Editor;
using NetStar.Plugin.CSharp;
using Xunit;

namespace NetStar.Tests;

public class ProjectAssetsReferenceLoaderTests
{
    [Fact]
    public async Task CSharpWorkspace_ResolvesXunitFromProjectAssetsJson()
    {
        var testProjectDir = FindRepoRoot();
        var refs = ProjectAssetsReferenceLoader.DiscoverReferenceAssemblies(
            Path.Combine(testProjectDir, "tests", "NetStar.Tests"));

        Assert.Contains(refs, p => Path.GetFileName(p).Equals("xunit.core.dll", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(refs, p => Path.GetFileName(p).Equals("xunit.assert.dll", StringComparison.OrdinalIgnoreCase));

        using var workspace = new CSharpWorkspaceService();
        workspace.SetAdditionalReferences(refs);

        var diagnostics = new CSharpDiagnosticProvider(workspace)
        {
            EnableSemanticDiagnostics = true
        };

        var doc = new TextDocument(
            """
            using Xunit;

            namespace Sample;

            public sealed class SampleTests
            {
                [Fact]
                public void Works()
                {
                    Assert.Equal(2, 1 + 1);
                }
            }
            """,
            Path.Combine(testProjectDir, "tests", "NetStar.Tests", "SampleTests.cs"));

        var result = await diagnostics.GetDiagnosticsAsync(doc, CancellationToken.None);
        Assert.DoesNotContain(result.Diagnostics, d => d.Id == "CS0246" || d.Id == "CS0103");
    }

    [Fact]
    public async Task CSharpWorkspace_ResolvesBlazorWebAppWithoutCs0012OrCs0246()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"netstar-blazor-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(tempDir, "Components"));
        try
        {
            await File.WriteAllTextAsync(
                Path.Combine(tempDir, "BlazorApp.csproj"),
                """
                <Project Sdk="Microsoft.NET.Sdk.Web">
                  <PropertyGroup>
                    <TargetFramework>net11.0</TargetFramework>
                    <ImplicitUsings>enable</ImplicitUsings>
                  </PropertyGroup>
                </Project>
                """);
            await File.WriteAllTextAsync(
                Path.Combine(tempDir, "Components", "App.razor"),
                "<h1>Hello</h1>");

            var refs = ProjectAssetsReferenceLoader.DiscoverReferenceAssemblies(tempDir);
            Assert.Contains(refs, p => Path.GetFileName(p).Equals("Microsoft.Extensions.Hosting.Abstractions.dll", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(refs, p => Path.GetFileName(p).Equals("Microsoft.Extensions.DependencyInjection.Abstractions.dll", StringComparison.OrdinalIgnoreCase));

            using var workspace = new CSharpWorkspaceService();
            workspace.SetAdditionalReferences(refs);
            workspace.SyncProjectContext(tempDir);

            var diagnostics = new CSharpDiagnosticProvider(workspace)
            {
                EnableSemanticDiagnostics = true
            };

            var doc = new TextDocument(
                """
                using BlazorApp.Components;

                var builder = WebApplication.CreateBuilder(args);
                builder.Services.AddRazorComponents()
                    .AddInteractiveServerComponents();

                var app = builder.Build();
                if (!app.Environment.IsDevelopment())
                {
                    app.UseExceptionHandler("/Error", createScopeForErrors: true);
                    app.UseHsts();
                }

                app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
                app.UseHttpsRedirection();
                app.MapStaticAssets();
                app.MapRazorComponents<App>()
                    .AddInteractiveServerRenderMode();
                app.Run();
                """,
                Path.Combine(tempDir, "Program.cs"));

            var result = await diagnostics.GetDiagnosticsAsync(doc, CancellationToken.None);
            var errors = result.Diagnostics
                .Where(d => d.Id is "CS0012" or "CS0246" or "CS0103" or "CS1061")
                .ToList();
            Assert.True(errors.Count == 0, string.Join(Environment.NewLine, errors.Select(e => $"{e.Id}: {e.Message}")));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "NetStar.sln")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate NetStar.sln above " + AppContext.BaseDirectory);
    }
}
