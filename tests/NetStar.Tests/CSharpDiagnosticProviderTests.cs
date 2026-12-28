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
}
