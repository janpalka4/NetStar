using NetStar.Core.Editor;
using NetStar.Plugin.CSharp;
using NetStar.Sdk;
using Xunit;

namespace NetStar.Tests;

public sealed class CSharpDiagnosticProviderTests
{
    [Fact]
    public async Task GetDiagnosticsAsync_ReportsSyntaxErrorsImmediately()
    {
        using var workspace = new CSharpWorkspaceService();
        var provider = new CSharpDiagnosticProvider(workspace)
        {
            EnableSemanticDiagnostics = false
        };

        var doc = new TextDocument("class Broken { void M() { var x = 1 } }", "Broken.cs", "csharp");
        var result = await provider.GetDiagnosticsAsync(doc, CancellationToken.None);

        Assert.Equal(doc.Version, result.DocumentVersion);
        Assert.Contains(result.Diagnostics, d => d.Id == "CS1002" && d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public async Task GetDiagnosticsAsync_ReportsSemanticErrorsOnlyWhenEnabled()
    {
        using var workspace = new CSharpWorkspaceService();
        var provider = new CSharpDiagnosticProvider(workspace)
        {
            EnableSemanticDiagnostics = false
        };

        var doc = new TextDocument("class Test { void M() { UnknownSymbolHere(); } }", "Test.cs", "csharp");

        var syntaxOnly = await provider.GetDiagnosticsAsync(doc, CancellationToken.None);
        Assert.DoesNotContain(syntaxOnly.Diagnostics, d => d.Id == "CS0103");

        provider.EnableSemanticDiagnostics = true;
        var withSemantic = await provider.GetDiagnosticsAsync(doc, CancellationToken.None);
        Assert.Contains(withSemantic.Diagnostics, d => d.Id == "CS0103" && d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public async Task GetDiagnosticsAsync_ReturnsEmptyForValidCode()
    {
        using var workspace = new CSharpWorkspaceService();
        var provider = new CSharpDiagnosticProvider(workspace)
        {
            EnableSemanticDiagnostics = true
        };

        var doc = new TextDocument("public class Valid { public int Add(int a, int b) => a + b; }", "Valid.cs", "csharp");
        var result = await provider.GetDiagnosticsAsync(doc, CancellationToken.None);

        Assert.Equal(doc.Version, result.DocumentVersion);
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Theory]
    [InlineData("#:package MimeKit@4.15.1")]
    [InlineData("#:sdk Microsoft.NET.Sdk.Web")]
    [InlineData("#:property PublishAot=false")]
    [InlineData("#:project ../Shared/Shared.csproj")]
    public async Task GetDiagnosticsAsync_AllowsFileBasedAppDirectives(string directive)
    {
        using var workspace = new CSharpWorkspaceService();
        var provider = new CSharpDiagnosticProvider(workspace)
        {
            EnableSemanticDiagnostics = true
        };

        var code = $"""
            {directive}

            Console.WriteLine("hello");
            """;

        var doc = new TextDocument(code, "app.cs", "csharp");
        var result = await provider.GetDiagnosticsAsync(doc, CancellationToken.None);

        Assert.Equal(doc.Version, result.DocumentVersion);
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public async Task GetDiagnosticsAsync_AllowsMultipleFileBasedAppDirectivesTogether()
    {
        using var workspace = new CSharpWorkspaceService();
        var provider = new CSharpDiagnosticProvider(workspace)
        {
            EnableSemanticDiagnostics = true
        };

        const string code = """
            #:sdk Microsoft.NET.Sdk.Web
            #:package MimeKit@4.15.1
            #:property PublishAot=false
            #:project ../Shared/Shared.csproj

            Console.WriteLine("hello");
            """;

        var doc = new TextDocument(code, "app.cs", "csharp");
        var result = await provider.GetDiagnosticsAsync(doc, CancellationToken.None);

        Assert.Equal(doc.Version, result.DocumentVersion);
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public async Task GetDiagnosticsAsync_ReportsCS9298_ForFileBasedDirectiveInsideProject()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"netstar-fbp-proj-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(tempRoot, "Demo.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\"></Project>");
            var csPath = Path.Combine(tempRoot, "Program.cs");
            const string code = """
                #:package MimeKit@4.15.1

                Console.WriteLine("hello");
                """;
            await File.WriteAllTextAsync(csPath, code);

            using var workspace = new CSharpWorkspaceService();
            workspace.SyncProjectContext(tempRoot);
            var provider = new CSharpDiagnosticProvider(workspace)
            {
                EnableSemanticDiagnostics = true
            };

            var doc = new TextDocument(code, csPath, "csharp");
            var result = await provider.GetDiagnosticsAsync(doc, CancellationToken.None);

            Assert.Contains(result.Diagnostics, d => d.Id == "CS9298" && d.Severity == DiagnosticSeverity.Error);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task GetDiagnosticsAsync_AllowsStandaloneFileOutsideOpenSolution()
    {
        var solutionDir = Path.Combine(Path.GetTempPath(), $"netstar-fbp-sln-{Guid.NewGuid():N}");
        var standaloneDir = Path.Combine(Path.GetTempPath(), $"netstar-fbp-standalone-{Guid.NewGuid():N}");
        Directory.CreateDirectory(solutionDir);
        Directory.CreateDirectory(standaloneDir);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(solutionDir, "App.sln"), string.Empty);
            var scriptPath = Path.Combine(standaloneDir, "script.cs");
            const string code = """
                #:package MimeKit@4.15.1

                Console.WriteLine("hello");
                """;
            await File.WriteAllTextAsync(scriptPath, code);

            using var workspace = new CSharpWorkspaceService();
            workspace.SyncProjectContext(solutionDir);
            var provider = new CSharpDiagnosticProvider(workspace)
            {
                EnableSemanticDiagnostics = true
            };

            var doc = new TextDocument(code, scriptPath, "csharp");
            var result = await provider.GetDiagnosticsAsync(doc, CancellationToken.None);

            Assert.DoesNotContain(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        }
        finally
        {
            Directory.Delete(solutionDir, recursive: true);
            Directory.Delete(standaloneDir, recursive: true);
        }
    }

    [Fact]
    public async Task GetDiagnosticsAsync_AllowsStandaloneScriptAlongsideSolutionWithoutCsproj()
    {
        var repoRoot = Path.Combine(Path.GetTempPath(), $"netstar-fbp-repo-{Guid.NewGuid():N}");
        var appDir = Path.Combine(repoRoot, "src", "App");
        var scriptsDir = Path.Combine(repoRoot, "scripts");
        Directory.CreateDirectory(appDir);
        Directory.CreateDirectory(scriptsDir);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(repoRoot, "Repo.sln"), string.Empty);
            await File.WriteAllTextAsync(Path.Combine(appDir, "App.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\"></Project>");
            var scriptPath = Path.Combine(scriptsDir, "GenTestDataA.cs");
            const string code = """
                #:package MimeKit@4.15.1

                using System.Text;

                var outDir = Path.Combine("testdata");
                Directory.CreateDirectory(outDir);
                var bytes = Encoding.ASCII.GetBytes("ok");
                """;
            await File.WriteAllTextAsync(scriptPath, code);

            using var workspace = new CSharpWorkspaceService();
            workspace.SyncProjectContext(repoRoot);
            var provider = new CSharpDiagnosticProvider(workspace)
            {
                EnableSemanticDiagnostics = true
            };

            var doc = new TextDocument(code, scriptPath, "csharp");
            var result = await provider.GetDiagnosticsAsync(doc, CancellationToken.None);

            Assert.DoesNotContain(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        }
        finally
        {
            Directory.Delete(repoRoot, recursive: true);
        }
    }

    [Fact]
    public async Task GetDiagnosticsAsync_AllowsMultipleStandaloneTopLevelFilesSimultaneously()
    {
        var standaloneDir = Path.Combine(Path.GetTempPath(), $"netstar-fbp-multi-{Guid.NewGuid():N}");
        Directory.CreateDirectory(standaloneDir);
        try
        {
            using var workspace = new CSharpWorkspaceService();
            var provider = new CSharpDiagnosticProvider(workspace)
            {
                EnableSemanticDiagnostics = true
            };

            const string code1 = """
                #:package MimeKit@4.15.1
                Console.WriteLine("one");
                """;
            const string code2 = """
                #:sdk Microsoft.NET.Sdk
                Console.WriteLine("two");
                """;

            var doc1 = new TextDocument(code1, Path.Combine(standaloneDir, "one.cs"), "csharp");
            var doc2 = new TextDocument(code2, Path.Combine(standaloneDir, "two.cs"), "csharp");

            var res1 = await provider.GetDiagnosticsAsync(doc1, CancellationToken.None);
            var res2 = await provider.GetDiagnosticsAsync(doc2, CancellationToken.None);

            Assert.DoesNotContain(res1.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
            Assert.DoesNotContain(res2.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        }
        finally
        {
            Directory.Delete(standaloneDir, recursive: true);
        }
    }
}
