using NetStar.Core.Editor;
using NetStar.Plugin.CSharp;
using NetStar.Sdk;
using Xunit;

namespace NetStar.Tests;

public sealed class RazorDiagnosticProviderTests
{
    [Fact]
    public async Task GetDiagnosticsAsync_ReportsSyntaxErrorAtMappedOffset()
    {
        using var workspace = new CSharpWorkspaceService();
        var csharpDiagnostics = new CSharpDiagnosticProvider(workspace)
        {
            EnableSemanticDiagnostics = false
        };
        var provider = new RazorDiagnosticProvider(csharpDiagnostics);

        const string content = """
            @page "/Error"
            @using System.Diagnostics

            @code {
                void Init()
                {
                    var x = Activity.
                }
            }
            """;

        var doc = new TextDocument(content, "Error.razor", "razor");
        var result = await provider.GetDiagnosticsAsync(doc, CancellationToken.None);

        Assert.Equal(doc.Version, result.DocumentVersion);
        Assert.NotEmpty(result.Diagnostics);
        Assert.Contains(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);

        var dotIndex = content.IndexOf("Activity.", StringComparison.Ordinal) + "Activity.".Length;
        Assert.Contains(result.Diagnostics, d => d.Start >= dotIndex - 1 && d.Start <= dotIndex + 2);
    }

    [Fact]
    public async Task GetDiagnosticsAsync_RespectsUsingDirectivesInRazorFile()
    {
        using var workspace = new CSharpWorkspaceService();
        var csharpDiagnostics = new CSharpDiagnosticProvider(workspace)
        {
            EnableSemanticDiagnostics = true
        };
        var provider = new RazorDiagnosticProvider(csharpDiagnostics);

        const string contentWithUsing = """
            @page "/Error"
            @using System.Text

            @code {
                private StringBuilder _sb = new();
            }
            """;

        var doc = new TextDocument(contentWithUsing, "Page.razor", "razor");
        var result = await provider.GetDiagnosticsAsync(doc, CancellationToken.None);

        Assert.DoesNotContain(result.Diagnostics, d => d.Id == "CS0246" && d.Message.Contains("StringBuilder"));
    }

    [Fact]
    public async Task GetDiagnosticsAsync_ReportsUnknownTypeWhenUsingMissing()
    {
        using var workspace = new CSharpWorkspaceService();
        var csharpDiagnostics = new CSharpDiagnosticProvider(workspace)
        {
            EnableSemanticDiagnostics = true
        };
        var provider = new RazorDiagnosticProvider(csharpDiagnostics);

        const string contentWithoutUsing = """
            @page "/Error"

            @code {
                private StringBuilder _sb = new();
            }
            """;

        var doc = new TextDocument(contentWithoutUsing, "Page.razor", "razor");
        var result = await provider.GetDiagnosticsAsync(doc, CancellationToken.None);

        var expectedStart = contentWithoutUsing.IndexOf("StringBuilder", StringComparison.Ordinal);
        Assert.Contains(
            result.Diagnostics,
            d => d.Id == "CS0246" && d.Start == expectedStart && d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public async Task GetDiagnosticsAsync_InheritsImportsFromParentDirectory()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"netstar-razor-diag-{Guid.NewGuid():N}");
        var pagesDir = Path.Combine(tempDir, "Components", "Pages");
        Directory.CreateDirectory(pagesDir);
        try
        {
            await File.WriteAllTextAsync(
                Path.Combine(tempDir, "Demo.csproj"),
                "<Project Sdk=\"Microsoft.NET.Sdk.Web\"><PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup></Project>");
            await File.WriteAllTextAsync(
                Path.Combine(tempDir, "Components", "_Imports.razor"),
                "@using System.Text\n");

            var pagePath = Path.Combine(pagesDir, "Home.razor");
            const string content = """
                @page "/"

                @code {
                    private StringBuilder _sb = new();
                }
                """;
            await File.WriteAllTextAsync(pagePath, content);

            using var workspace = new CSharpWorkspaceService();
            var csharpDiagnostics = new CSharpDiagnosticProvider(workspace)
            {
                EnableSemanticDiagnostics = true
            };
            var provider = new RazorDiagnosticProvider(csharpDiagnostics);

            var doc = new TextDocument(content, pagePath, "razor");
            var result = await provider.GetDiagnosticsAsync(doc, CancellationToken.None);

            Assert.DoesNotContain(result.Diagnostics, d => d.Id == "CS0246" && d.Message.Contains("StringBuilder"));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task GetDiagnosticsAsync_BlazorComponentHasNoFalsePositivesForComponentBaseNullableOrAttributes()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"netstar-razor-blazor-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            await File.WriteAllTextAsync(
                Path.Combine(tempDir, "DemoWeb.csproj"),
                """
                <Project Sdk="Microsoft.NET.Sdk.Web">
                  <PropertyGroup>
                    <TargetFramework>net11.0</TargetFramework>
                    <Nullable>enable</Nullable>
                    <ImplicitUsings>enable</ImplicitUsings>
                  </PropertyGroup>
                </Project>
                """);

            const string content = """
                @page "/Error"
                @using System.Diagnostics

                @code {
                    [CascadingParameter]
                    private HttpContext? HttpContext { get; set; }

                    [PersistentState]
                    public string? RequestId { get; set; }

                    private bool ShowRequestId => !string.IsNullOrEmpty(RequestId);

                    protected override void OnInitialized()
                    {
                        RequestId ??= Activity.Current?.Id ?? HttpContext?.TraceIdentifier;
                    }
                }
                """;

            var pagePath = Path.Combine(tempDir, "Error.razor");
            await File.WriteAllTextAsync(pagePath, content);

            var refs = ProjectAssetsReferenceLoader.DiscoverReferenceAssemblies(tempDir);
            using var workspace = new CSharpWorkspaceService();
            workspace.SetAdditionalReferences(refs);
            workspace.SyncProjectContext(tempDir);

            var csharpDiagnostics = new CSharpDiagnosticProvider(workspace)
            {
                EnableSemanticDiagnostics = true
            };
            var provider = new RazorDiagnosticProvider(csharpDiagnostics);

            var doc = new TextDocument(content, pagePath, "razor");
            var result = await provider.GetDiagnosticsAsync(doc, CancellationToken.None);

            Assert.DoesNotContain(result.Diagnostics, d => d.Id == "CS0115");
            Assert.DoesNotContain(result.Diagnostics, d => d.Id == "CS0246");
            Assert.DoesNotContain(result.Diagnostics, d => d.Id == "CS8632");
            Assert.DoesNotContain(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task GetDiagnosticsAsync_CshtmlViewResolvesViewDataAndLayout()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"netstar-cshtml-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            await File.WriteAllTextAsync(
                Path.Combine(tempDir, "MvcWeb.csproj"),
                """
                <Project Sdk="Microsoft.NET.Sdk.Web">
                  <PropertyGroup>
                    <TargetFramework>net11.0</TargetFramework>
                    <Nullable>enable</Nullable>
                    <ImplicitUsings>enable</ImplicitUsings>
                  </PropertyGroup>
                </Project>
                """);

            const string content = """
                @{
                    ViewData["Title"] = "Home Page";
                }

                <div class="text-center">
                    <h1 class="display-4">Welcome</h1>
                </div>
                """;

            var viewPath = Path.Combine(tempDir, "Index.cshtml");
            await File.WriteAllTextAsync(viewPath, content);

            var refs = ProjectAssetsReferenceLoader.DiscoverReferenceAssemblies(tempDir);
            using var workspace = new CSharpWorkspaceService();
            workspace.SetAdditionalReferences(refs);
            workspace.SyncProjectContext(tempDir);

            var csharpDiagnostics = new CSharpDiagnosticProvider(workspace)
            {
                EnableSemanticDiagnostics = true
            };
            var provider = new RazorDiagnosticProvider(csharpDiagnostics);

            var doc = new TextDocument(content, viewPath, "razor");
            var result = await provider.GetDiagnosticsAsync(doc, CancellationToken.None);

            Assert.DoesNotContain(result.Diagnostics, d => d.Id == "CS0103");
            Assert.DoesNotContain(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }
}
