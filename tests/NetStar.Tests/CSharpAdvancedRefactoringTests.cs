using NetStar.Core.Editor;
using NetStar.Plugin.CSharp;
using NetStar.Sdk;
using Xunit;

namespace NetStar.Tests;

public sealed class CSharpAdvancedRefactoringTests : IDisposable
{
    private readonly string _tempDir;

    public CSharpAdvancedRefactoringTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"netstar_adv_tests_{Guid.NewGuid():N}");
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

    private string CreateProject(string name)
    {
        var dir = Path.Combine(_tempDir, name);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, $"{name}.csproj"), """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net11.0</TargetFramework>
              </PropertyGroup>
            </Project>
            """);
        return dir;
    }

    [Fact]
    public async Task ChangeSignatureProvider_ReordersAndAddsParametersAcrossCallSites()
    {
        var projDir = CreateProject("SigApp");
        var fileA = Path.Combine(projDir, "MathHelper.cs");
        var fileB = Path.Combine(projDir, "Caller.cs");

        const string codeA = """
            namespace SigApp;

            public class MathHelper
            {
                public int Combine(int a, string b)
                {
                    return a + b.Length;
                }
            }
            """;
        const string codeB = """
            namespace SigApp;

            public class Caller
            {
                public int Run(MathHelper h) => h.Combine(1, "hi");
            }
            """;

        File.WriteAllText(fileA, codeA);
        File.WriteAllText(fileB, codeB);

        using var workspace = new CSharpWorkspaceService();
        workspace.SyncProjectContext(_tempDir);
        workspace.SyncFileFromDisk(fileA, codeA);
        workspace.SyncFileFromDisk(fileB, codeB);

        var provider = new CSharpChangeSignatureProvider(workspace);
        var docA = new TextDocument(codeA, fileA, "csharp");
        var pos = codeA.IndexOf("Combine", StringComparison.Ordinal) + 2;

        var info = await provider.PrepareChangeSignatureAsync(docA, pos, CancellationToken.None);
        Assert.NotNull(info);
        Assert.Equal(2, info!.Parameters.Count);

        var req = new ChangeSignatureRequest([
            new ParameterSignatureInfo("label", "string", 1),
            new ParameterSignatureInfo("a", "int", 0),
            new ParameterSignatureInfo("scale", "int", -1, "1")
        ]);

        var result = await provider.ApplyChangeSignatureAsync(docA, pos, req, CancellationToken.None);
        Assert.Null(result.ErrorMessage);

        var editA = Assert.Single(result.FileEdits, fe => fe.FilePath == fileA);
        var updatedA = CSharpNamespaceHelper.ApplyEdits(codeA, editA.Edits);
        Assert.Contains("public int Combine(string label, int a, int scale = 1)", updatedA);
        Assert.Contains("label.Length", updatedA);

        var editB = Assert.Single(result.FileEdits, fe => fe.FilePath == fileB);
        var updatedB = CSharpNamespaceHelper.ApplyEdits(codeB, editB.Edits);
        Assert.Contains("h.Combine(\"hi\", 1, 1)", updatedB);
    }

    [Fact]
    public async Task SafeDeleteProvider_FindsReferencesAcrossFiles()
    {
        var projDir = CreateProject("DelApp");
        var fileA = Path.Combine(projDir, "Target.cs");
        var fileB = Path.Combine(projDir, "User.cs");

        const string codeA = """
            namespace DelApp;

            public class Target
            {
                public void Used() { }
                public void Unused() { }
            }
            """;
        const string codeB = """
            namespace DelApp;

            public class User
            {
                public void Go(Target t) => t.Used();
            }
            """;

        File.WriteAllText(fileA, codeA);
        File.WriteAllText(fileB, codeB);

        using var workspace = new CSharpWorkspaceService();
        workspace.SyncProjectContext(_tempDir);
        workspace.SyncFileFromDisk(fileA, codeA);
        workspace.SyncFileFromDisk(fileB, codeB);

        var provider = new CSharpSafeDeleteProvider(workspace);
        var docA = new TextDocument(codeA, fileA, "csharp");

        var usedCheck = await provider.CheckSafeDeleteAsync(docA, codeA.IndexOf("Used", StringComparison.Ordinal) + 1, CancellationToken.None);
        Assert.NotNull(usedCheck);
        Assert.False(usedCheck!.CanDeleteSafely);
        Assert.NotEmpty(usedCheck.References);

        var unusedCheck = await provider.CheckSafeDeleteAsync(docA, codeA.IndexOf("Unused", StringComparison.Ordinal) + 1, CancellationToken.None);
        Assert.NotNull(unusedCheck);
        Assert.True(unusedCheck!.CanDeleteSafely);
    }

    [Fact]
    public void EditorConfigReader_ParsesDiagnosticSeveritiesAndStyle()
    {
        var projDir = CreateProject("CfgApp");
        var filePath = Path.Combine(projDir, "Demo.cs");
        File.WriteAllText(Path.Combine(projDir, ".editorconfig"), """
            root = true

            [*.cs]
            indent_size = 2
            csharp_style_namespace_declarations = file_scoped
            dotnet_diagnostic.NS0011.severity = none
            """);

        var settings = CSharpEditorConfigSettings.LoadForFile(filePath);
        Assert.Equal(2, settings.IndentSize);
        Assert.True(settings.PreferFileScopedNamespace);
        Assert.True(settings.IsDiagnosticDisabled("NS0011"));
        Assert.False(settings.IsDiagnosticDisabled("NS0012"));
    }

    [Fact]
    public void LiveTemplates_ExpandsClassicAndPostfixTemplates()
    {
        var prop = CSharpLiveTemplates.TryExpand("    prop", 8);
        Assert.NotNull(prop);
        Assert.Contains("public int MyProperty { get; set; }", prop!.NewText);

        var postfix = CSharpLiveTemplates.TryExpand("    items.foreach", 17);
        Assert.NotNull(postfix);
        Assert.Contains("foreach (var item in items)", postfix!.NewText);

        var varPostfix = CSharpLiveTemplates.TryExpand("    expr.var", 12);
        Assert.NotNull(varPostfix);
        Assert.Equal("var value = expr;", varPostfix!.NewText);
    }

    [Fact]
    public async Task AdvancedActions_LinqSimplify_ConcatInterpolation_ExplicitInterface_ForEachToFor()
    {
        const string code = """
            public interface IWorker
            {
                void Run();
            }

            public class Demo : IWorker
            {
                public void Test(List<int> items, string name)
                {
                    var x = items.Where(i => i > 0).FirstOrDefault();
                    var hasAny = items.Count() > 0;
                    var msg = "Hello " + name;
                    foreach (var item in items)
                    {
                        Console.WriteLine(item);
                    }
                }
            }
            """;

        using var workspace = new CSharpWorkspaceService();
        var provider = new CSharpCodeActionProvider(workspace);
        var doc = new TextDocument(code, "Demo.cs");

        var wherePos = code.IndexOf("FirstOrDefault", StringComparison.Ordinal) + 2;
        var linqActions = await provider.GetCodeActionsAsync(doc, wherePos, CancellationToken.None);
        var simplify = Assert.Single(linqActions, a => a.Title == "Simplify to '.FirstOrDefault(...)'");
        Assert.Contains("items.FirstOrDefault(i => i > 0)", CSharpNamespaceHelper.ApplyEdits(code, simplify.Edits));

        var countPos = code.IndexOf("Count()", StringComparison.Ordinal) + 1;
        var anyActions = await provider.GetCodeActionsAsync(doc, countPos, CancellationToken.None);
        Assert.Contains(anyActions, a => a.Title == "Replace with 'items.Any()'");

        var concatPos = code.IndexOf("\"Hello \"", StringComparison.Ordinal) + 2;
        var concatActions = await provider.GetCodeActionsAsync(doc, concatPos, CancellationToken.None);
        var interp = Assert.Single(concatActions, a => a.Title == "Convert concatenation to string interpolation");
        Assert.Contains("$\"Hello {name}\"", CSharpNamespaceHelper.ApplyEdits(code, interp.Edits));

        var classPos = code.IndexOf("IWorker", code.IndexOf("class Demo", StringComparison.Ordinal), StringComparison.Ordinal) + 2;
        var ifaceActions = await provider.GetCodeActionsAsync(doc, classPos, CancellationToken.None);
        Assert.Contains(ifaceActions, a => a.Title == "Implement interface 'IWorker' explicitly");

        var fePos = code.IndexOf("foreach", StringComparison.Ordinal) + 2;
        var feActions = await provider.GetCodeActionsAsync(doc, fePos, CancellationToken.None);
        Assert.Contains(feActions, a => a.Title == "Convert 'foreach' to 'for'");
    }

    [Fact]
    public async Task CleanCodeAnalyzer_DetectsUnusedMethodParameterLinqAndConcat()
    {
        var projDir = CreateProject("Clean2");
        var filePath = Path.Combine(projDir, "Sample.cs");
        const string code = """
            namespace Clean2;

            public class Sample
            {
                private void DeadMethod(int unusedParam)
                {
                    var items = new List<int>();
                    var x = items.Where(i => i > 0).FirstOrDefault();
                    var y = items.Count() > 0;
                    var msg = "Hi " + x;
                }
            }
            """;

        File.WriteAllText(filePath, code);
        using var workspace = new CSharpWorkspaceService();
        workspace.SyncProjectContext(_tempDir);
        var diagProvider = new CSharpDiagnosticProvider(workspace) { EnableSemanticDiagnostics = true };
        var doc = new TextDocument(code, filePath, "csharp");

        var result = await diagProvider.GetDiagnosticsAsync(doc, CancellationToken.None);

        Assert.Contains(result.Diagnostics, d => d.Id == CSharpCleanCodeAnalyzer.UnusedMethodId && d.IsFaded);
        Assert.Contains(result.Diagnostics, d => d.Id == CSharpCleanCodeAnalyzer.UnusedParameterId && d.IsFaded);
        Assert.Contains(result.Diagnostics, d => d.Id == CSharpCleanCodeAnalyzer.LinqSimplificationId);
        Assert.Contains(result.Diagnostics, d => d.Id == CSharpCleanCodeAnalyzer.StringConcatInterpolationId);
    }
}
