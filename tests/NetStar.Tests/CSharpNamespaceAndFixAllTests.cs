using NetStar.Core.Editor;
using NetStar.Plugin.CSharp;
using NetStar.Sdk;
using Xunit;

namespace NetStar.Tests;

public sealed class CSharpNamespaceAndFixAllTests : IDisposable
{
    private readonly string _tempDir;

    public CSharpNamespaceAndFixAllTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"netstar_ns_tests_{Guid.NewGuid():N}");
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

    private string CreateProject(string projectName, string? rootNamespace = null)
    {
        var projectDir = Path.Combine(_tempDir, projectName);
        Directory.CreateDirectory(projectDir);
        var rootNsTag = rootNamespace is not null ? $"<RootNamespace>{rootNamespace}</RootNamespace>" : string.Empty;
        var csprojPath = Path.Combine(projectDir, $"{projectName}.csproj");
        File.WriteAllText(csprojPath, $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net11.0</TargetFramework>
                {rootNsTag}
              </PropertyGroup>
            </Project>
            """);
        return projectDir;
    }

    [Fact]
    public void FileTemplateProvider_CreatesNamespaceAndClassMatchingProjectAndFolders()
    {
        var projectDir = CreateProject("MyApp", "Custom.Root");
        var servicesDir = Path.Combine(projectDir, "Services", "Orders");
        Directory.CreateDirectory(servicesDir);
        var filePath = Path.Combine(servicesDir, "OrderService.cs");

        var provider = new CSharpFileTemplateProvider();
        var content = provider.CreateInitialContent(filePath, _tempDir);

        Assert.NotNull(content);
        Assert.Contains("namespace Custom.Root.Services.Orders;", content);
        Assert.Contains("public class OrderService", content);
    }

    [Fact]
    public void FileTemplateProvider_CreatesInterfaceForIPrefixedFileName()
    {
        var projectDir = CreateProject("SampleProj");
        var filePath = Path.Combine(projectDir, "IService.cs");

        var provider = new CSharpFileTemplateProvider();
        var content = provider.CreateInitialContent(filePath, _tempDir);

        Assert.NotNull(content);
        Assert.Contains("namespace SampleProj;", content);
        Assert.Contains("public interface IService", content);
    }

    [Fact]
    public async Task DiagnosticProvider_ReportsWarningForMissingAndMismatchedNamespace()
    {
        var projectDir = CreateProject("DemoApp");
        var modelsDir = Path.Combine(projectDir, "Models");
        Directory.CreateDirectory(modelsDir);

        var missingNsPath = Path.Combine(modelsDir, "Missing.cs");
        var wrongNsPath = Path.Combine(modelsDir, "Wrong.cs");
        var validNsPath = Path.Combine(modelsDir, "Valid.cs");

        using var workspace = new CSharpWorkspaceService();
        var provider = new CSharpDiagnosticProvider(workspace);

        var missingDoc = new TextDocument("public class Missing { }", missingNsPath, "csharp");
        var missingResult = await provider.GetDiagnosticsAsync(missingDoc, CancellationToken.None);
        Assert.Contains(missingResult.Diagnostics, d =>
            d.Id == CSharpNamespaceHelper.NamespaceMismatchDiagnosticId &&
            d.Severity == DiagnosticSeverity.Warning &&
            d.Message.Contains("DemoApp.Models"));

        var wrongDoc = new TextDocument("namespace Wrong.Ns;\npublic class Wrong { }", wrongNsPath, "csharp");
        var wrongResult = await provider.GetDiagnosticsAsync(wrongDoc, CancellationToken.None);
        Assert.Contains(wrongResult.Diagnostics, d =>
            d.Id == CSharpNamespaceHelper.NamespaceMismatchDiagnosticId &&
            d.Severity == DiagnosticSeverity.Warning &&
            d.Message.Contains("Wrong.Ns") &&
            d.Message.Contains("DemoApp.Models"));

        var validDoc = new TextDocument("namespace DemoApp.Models;\npublic class Valid { }", validNsPath, "csharp");
        var validResult = await provider.GetDiagnosticsAsync(validDoc, CancellationToken.None);
        Assert.DoesNotContain(validResult.Diagnostics, d => d.Id == CSharpNamespaceHelper.NamespaceMismatchDiagnosticId);
    }

    [Fact]
    public async Task CodeActionProvider_FixNamespace_OffersFileProjectAndSolutionScopes()
    {
        var projA = CreateProject("ProjA");
        var projB = CreateProject("ProjB");
        var subDirA = Path.Combine(projA, "Domain");
        Directory.CreateDirectory(subDirA);

        var fileA1 = Path.Combine(subDirA, "Entity.cs");
        var fileA2 = Path.Combine(projA, "Helper.cs");
        var fileB1 = Path.Combine(projB, "Worker.cs");

        const string codeA1 = "namespace Wrong;\npublic class Entity { }";
        const string codeA2 = "public class Helper { }";
        const string codeB1 = "namespace Bad;\npublic class Worker { }";

        File.WriteAllText(fileA1, codeA1);
        File.WriteAllText(fileA2, codeA2);
        File.WriteAllText(fileB1, codeB1);

        using var workspace = new CSharpWorkspaceService();
        workspace.SyncProjectContext(_tempDir);
        var provider = new CSharpCodeActionProvider(workspace);
        var doc = new TextDocument(codeA1, fileA1, "csharp");

        var actions = await provider.GetCodeActionsAsync(doc, 0, CancellationToken.None);

        var fileAction = Assert.Single(actions, a => a.Scope == CodeActionScope.File && a.Title == "Fix namespace to 'ProjA.Domain'");
        var updatedA1 = CSharpNamespaceHelper.ApplyEdits(codeA1, fileAction.Edits);
        Assert.Contains("namespace ProjA.Domain;", updatedA1);

        var projAction = Assert.Single(actions, a => a.Scope == CodeActionScope.Project && a.Title == "Fix namespaces");
        Assert.NotNull(projAction.AdditionalFileEdits);
        Assert.Contains(projAction.AdditionalFileEdits!, fe => fe.FilePath == fileA2);
        Assert.DoesNotContain(projAction.AdditionalFileEdits!, fe => fe.FilePath == fileB1);

        var solAction = Assert.Single(actions, a => a.Scope == CodeActionScope.Solution && a.Title == "Fix namespaces");
        Assert.NotNull(solAction.AdditionalFileEdits);
        Assert.Contains(solAction.AdditionalFileEdits!, fe => fe.FilePath == fileA2);
        Assert.Contains(solAction.AdditionalFileEdits!, fe => fe.FilePath == fileB1);
    }

    [Fact]
    public async Task CodeActionProvider_AddMissingUsings_OffersInFileProjectAndSolutionScopes()
    {
        var projDir = CreateProject("UsingApp");
        var file1 = Path.Combine(projDir, "First.cs");
        var file2 = Path.Combine(projDir, "Second.cs");

        const string code1 = """
            namespace UsingApp;

            public class First
            {
                public void Run()
                {
                    StringBuilder sb = new();
                    CultureInfo ci = CultureInfo.InvariantCulture;
                }
            }
            """;
        const string code2 = """
            namespace UsingApp;

            public class Second
            {
                public StringBuilder Create() => new();
            }
            """;

        File.WriteAllText(file1, code1);
        File.WriteAllText(file2, code2);

        using var workspace = new CSharpWorkspaceService();
        workspace.SyncProjectContext(_tempDir);
        workspace.SyncFileFromDisk(file1, code1);
        workspace.SyncFileFromDisk(file2, code2);

        var provider = new CSharpCodeActionProvider(workspace);
        var doc = new TextDocument(code1, file1, "csharp");
        var pos = code1.IndexOf("StringBuilder", StringComparison.Ordinal) + 3;

        var actions = await provider.GetCodeActionsAsync(doc, pos, CancellationToken.None);

        Assert.Contains(actions, a => a.Title == "using System.Text;" && a.Scope == CodeActionScope.Single);

        var inFile = Assert.Single(actions, a => a.Title == "Add missing usings" && a.Scope == CodeActionScope.File);
        var updated1 = CSharpNamespaceHelper.ApplyEdits(code1, inFile.Edits);
        Assert.Contains("using System.Text;", updated1);
        Assert.Contains("using System.Globalization;", updated1);

        var inProject = Assert.Single(actions, a => a.Title == "Add missing usings" && a.Scope == CodeActionScope.Project);
        Assert.NotNull(inProject.AdditionalFileEdits);
        var secondEdit = Assert.Single(inProject.AdditionalFileEdits!, fe => fe.FilePath == file2);
        var updated2 = CSharpNamespaceHelper.ApplyEdits(code2, secondEdit.Edits);
        Assert.Contains("using System.Text;", updated2);

        Assert.Contains(actions, a => a.Title == "Add missing usings" && a.Scope == CodeActionScope.Solution);
    }
}
