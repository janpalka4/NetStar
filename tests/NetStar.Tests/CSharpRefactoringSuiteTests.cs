using NetStar.Core.Editor;
using NetStar.Plugin.CSharp;
using NetStar.Sdk;
using Xunit;

namespace NetStar.Tests;

public sealed class CSharpRefactoringSuiteTests : IDisposable
{
    private readonly string _tempDir;

    public CSharpRefactoringSuiteTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"netstar_refactor_tests_{Guid.NewGuid():N}");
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

    private string CreateProject(string projectName)
    {
        var projectDir = Path.Combine(_tempDir, projectName);
        Directory.CreateDirectory(projectDir);
        File.WriteAllText(Path.Combine(projectDir, $"{projectName}.csproj"), """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net11.0</TargetFramework>
              </PropertyGroup>
            </Project>
            """);
        return projectDir;
    }

    [Fact]
    public async Task RenameProvider_RenamesTypeAcrossFilesAndRequestsFileRename()
    {
        var projDir = CreateProject("RenameApp");
        var fileA = Path.Combine(projDir, "OldService.cs");
        var fileB = Path.Combine(projDir, "Consumer.cs");

        const string codeA = """
            namespace RenameApp;

            public class OldService
            {
                public OldService() { }
            }
            """;
        const string codeB = """
            namespace RenameApp;

            public class Consumer
            {
                private readonly OldService _svc = new OldService();
            }
            """;

        File.WriteAllText(fileA, codeA);
        File.WriteAllText(fileB, codeB);

        using var workspace = new CSharpWorkspaceService();
        workspace.SyncProjectContext(_tempDir);
        workspace.SyncFileFromDisk(fileA, codeA);
        workspace.SyncFileFromDisk(fileB, codeB);

        var rename = new CSharpRenameProvider(workspace);
        var docA = new TextDocument(codeA, fileA, "csharp");
        var pos = codeA.IndexOf("OldService", StringComparison.Ordinal) + 2;

        var target = await rename.PrepareRenameAsync(docA, pos, CancellationToken.None);
        Assert.NotNull(target);
        Assert.Equal("OldService", target!.SymbolName);
        Assert.True(target.SupportsFileRename);

        var result = await rename.RenameAsync(docA, pos, "NewService", renameFile: true, CancellationToken.None);
        Assert.Null(result.ErrorMessage);
        Assert.Equal(fileA, result.RenameFromFilePath);
        Assert.Equal(Path.Combine(projDir, "NewService.cs"), result.RenameToFilePath);

        var editA = Assert.Single(result.FileEdits, fe => fe.FilePath == fileA);
        var updatedA = CSharpNamespaceHelper.ApplyEdits(codeA, editA.Edits);
        Assert.Contains("public class NewService", updatedA);
        Assert.Contains("public NewService()", updatedA);

        var editB = Assert.Single(result.FileEdits, fe => fe.FilePath == fileB);
        var updatedB = CSharpNamespaceHelper.ApplyEdits(codeB, editB.Edits);
        Assert.Contains("private readonly NewService _svc = new NewService();", updatedB);
    }

    [Fact]
    public async Task CleanCodeAnalyzer_ReportsFadedUnusedCodeAndCleanCodeHints()
    {
        var projDir = CreateProject("CleanApp");
        var filePath = Path.Combine(projDir, "Sample.cs");

        const string code = """
            using System.Xml;

            namespace CleanApp
            {
                public interface badInterface { }

                public class Sample
                {
                    private int unusedField;
                    private int readonlyCandidate = 5;

                    // TODO: refactor this
                    public async void badAsync()
                    {
                        try
                        {
                            string s = string.Format("hi {0}", 1);
                            var list = new List<int>();
                            List<int> list2 = new List<int>();
                        }
                        catch
                        {
                        }
                    }
                }
            }
            """;

        File.WriteAllText(filePath, code);
        using var workspace = new CSharpWorkspaceService();
        workspace.SyncProjectContext(_tempDir);
        var diagProvider = new CSharpDiagnosticProvider(workspace) { EnableSemanticDiagnostics = true };
        var doc = new TextDocument(code, filePath, "csharp");

        var result = await diagProvider.GetDiagnosticsAsync(doc, CancellationToken.None);

        Assert.Contains(result.Diagnostics, d => d.Id == "CS8019" && d.IsFaded);
        Assert.Contains(result.Diagnostics, d => d.Id == CSharpCleanCodeAnalyzer.UnusedMemberId && d.IsFaded);
        Assert.Contains(result.Diagnostics, d => d.Id == CSharpCleanCodeAnalyzer.MakeReadonlyId);
        Assert.Contains(result.Diagnostics, d => d.Id == CSharpCleanCodeAnalyzer.NamingConventionId);
        Assert.Contains(result.Diagnostics, d => d.Id == CSharpCleanCodeAnalyzer.EmptyBlockId);
        Assert.Contains(result.Diagnostics, d => d.Id == CSharpCleanCodeAnalyzer.FileScopedNamespaceId);
        Assert.Contains(result.Diagnostics, d => d.Id == CSharpCleanCodeAnalyzer.AsyncVoidId);
        Assert.Contains(result.Diagnostics, d => d.Id == CSharpCleanCodeAnalyzer.UseInterpolationId);
        Assert.Contains(result.Diagnostics, d => d.Id == CSharpCleanCodeAnalyzer.TodoCommentId);
        Assert.Contains(result.Diagnostics, d => d.Id == CSharpCleanCodeAnalyzer.TargetTypedNewId);
    }

    [Fact]
    public async Task UsingCleanupAndBlockToFileScopedNamespace_WorkProperly()
    {
        var projDir = CreateProject("UsingClean");
        var filePath = Path.Combine(projDir, "Demo.cs");
        const string code = """
            using Zebra.Ns;
            using System.Text;
            using System;

            namespace UsingClean
            {
                public class Demo
                {
                    public void Run()
                    {
                        var sb = new StringBuilder();
                    }
                }
            }
            """;

        File.WriteAllText(filePath, code);
        using var workspace = new CSharpWorkspaceService();
        workspace.SyncProjectContext(_tempDir);
        var provider = new CSharpCodeActionProvider(workspace);
        var doc = new TextDocument(code, filePath, "csharp");

        var usingActions = await provider.GetCodeActionsAsync(doc, 10, CancellationToken.None);
        var removeAndSort = Assert.Single(usingActions, a => a.Title == "Remove and sort usings" && a.Scope == CodeActionScope.File);
        var afterUsings = CSharpNamespaceHelper.ApplyEdits(code, removeAndSort.Edits);
        Assert.DoesNotContain("Zebra.Ns", afterUsings);
        Assert.Contains("using System.Text;", afterUsings);

        var nsPos = afterUsings.IndexOf("namespace ", StringComparison.Ordinal) + 3;
        var doc2 = new TextDocument(afterUsings, filePath, "csharp");
        var nsActions = await provider.GetCodeActionsAsync(doc2, nsPos, CancellationToken.None);
        var convertNs = Assert.Single(nsActions, a => a.Title == "Convert to file-scoped namespace" && a.Scope == CodeActionScope.File);
        var afterNs = CSharpNamespaceHelper.ApplyEdits(afterUsings, convertNs.Edits);
        Assert.Contains("namespace UsingClean;", afterNs);
    }

    [Fact]
    public async Task Phase2ContextRefactorings_InvertIf_ExpressionBody_TargetTypedNew_Interpolation()
    {
        const string code = """
            public class Demo
            {
                public int Calc(bool flag)
                {
                    if (flag)
                        return 1;
                    else
                        return 2;
                }

                public string Greet(string name)
                {
                    return string.Format("Hello {0}", name);
                }

                public void Init()
                {
                    List<int> items = new List<int>();
                }
            }
            """;

        using var workspace = new CSharpWorkspaceService();
        var provider = new CSharpCodeActionProvider(workspace);
        var doc = new TextDocument(code, "Demo.cs");

        var ifPos = code.IndexOf("if (flag)", StringComparison.Ordinal) + 1;
        var ifActions = await provider.GetCodeActionsAsync(doc, ifPos, CancellationToken.None);
        Assert.Contains(ifActions, a => a.Title == "Invert 'if' statement");
        Assert.Contains(ifActions, a => a.Title == "Convert 'if' to ternary expression");

        var fmtPos = code.IndexOf("string.Format", StringComparison.Ordinal) + 3;
        var fmtActions = await provider.GetCodeActionsAsync(doc, fmtPos, CancellationToken.None);
        var interp = Assert.Single(fmtActions, a => a.Title == "Convert to string interpolation");
        Assert.Contains("$\"Hello {name}\"", CSharpNamespaceHelper.ApplyEdits(code, interp.Edits));

        var newPos = code.IndexOf("new List<int>()", StringComparison.Ordinal) + 2;
        var newActions = await provider.GetCodeActionsAsync(doc, newPos, CancellationToken.None);
        var targetNew = Assert.Single(newActions, a => a.Title == "Use target-typed 'new()'");
        Assert.Contains("List<int> items = new();", CSharpNamespaceHelper.ApplyEdits(code, targetNew.Edits));
    }

    [Fact]
    public async Task Phase3And4_GenerateCtor_ExtractMethod_ExtractInterface_EncapsulateField()
    {
        var projDir = CreateProject("StructApp");
        var filePath = Path.Combine(projDir, "OrderProcessor.cs");
        const string code = """
            namespace StructApp;

            public class OrderProcessor
            {
                public int count;

                public int Compute(int a, int b)
                {
                    var sum = a + b;
                    var doubled = sum * 2;
                    return doubled;
                }
            }
            """;

        File.WriteAllText(filePath, code);
        using var workspace = new CSharpWorkspaceService();
        workspace.SyncProjectContext(_tempDir);
        var provider = new CSharpCodeActionProvider(workspace);
        var doc = new TextDocument(code, filePath, "csharp");

        // Header actions: Generate constructor & Extract interface & ToString
        var classPos = code.IndexOf("OrderProcessor", StringComparison.Ordinal) + 2;
        var headerActions = await provider.GetCodeActionsAsync(doc, classPos, CancellationToken.None);
        Assert.Contains(headerActions, a => a.Title.StartsWith("Generate constructor", StringComparison.Ordinal));
        Assert.Contains(headerActions, a => a.Title == "Generate 'ToString()' override");
        var extractIface = Assert.Single(headerActions, a => a.Title == "Extract interface 'IOrderProcessor'");
        Assert.NotNull(extractIface.NewFilePath);
        Assert.Contains("public interface IOrderProcessor", extractIface.NewFileContent);

        // Encapsulate field
        var fieldPos = code.IndexOf("count", StringComparison.Ordinal) + 1;
        var fieldActions = await provider.GetCodeActionsAsync(doc, fieldPos, CancellationToken.None);
        var encap = Assert.Single(fieldActions, a => a.Title.StartsWith("Encapsulate field 'count'", StringComparison.Ordinal));
        Assert.Contains("public int Count", CSharpNamespaceHelper.ApplyEdits(code, encap.Edits));

        // Extract method with selection
        var selStart = code.IndexOf("var sum = a + b;", StringComparison.Ordinal);
        var selEnd = code.IndexOf("var doubled = sum * 2;", StringComparison.Ordinal) + "var doubled = sum * 2;".Length;
        var extractActions = await provider.GetCodeActionsAsync(doc, selStart, selEnd, CancellationToken.None);
        var extractMethod = Assert.Single(extractActions, a => a.Title == "Extract method 'ExtractedMethod'");
        var extracted = CSharpNamespaceHelper.ApplyEdits(code, extractMethod.Edits);
        Assert.Contains("private int ExtractedMethod(int a, int b)", extracted);
        Assert.Contains("return doubled;", extracted);
    }

    [Fact]
    public async Task CodeCleanupProvider_CleansNamespaceUsingsAndFormatsFile()
    {
        var projDir = CreateProject("CleanupApp");
        var filePath = Path.Combine(projDir, "Messy.cs");
        const string messy = """
            using System.Xml;
            using System.Text;

            namespace WrongNs
            {
                public class Messy{public void Run(){var sb=new StringBuilder();}}
            }
            """;

        File.WriteAllText(filePath, messy);
        using var workspace = new CSharpWorkspaceService();
        workspace.SyncProjectContext(_tempDir);
        var cleanup = new CSharpCodeCleanupProvider(workspace);
        var doc = new TextDocument(messy, filePath, "csharp");

        var edits = await cleanup.CleanupAsync(doc, CodeActionScope.File, new FormattingOptions(), CancellationToken.None);
        var single = Assert.Single(edits);
        var cleaned = CSharpNamespaceHelper.ApplyEdits(messy, single.Edits);

        Assert.DoesNotContain("System.Xml", cleaned);
        Assert.Contains("namespace CleanupApp;", cleaned);
        Assert.Contains("public class Messy", cleaned);
    }
}
