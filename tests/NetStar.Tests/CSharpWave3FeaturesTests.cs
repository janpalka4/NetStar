using NetStar.Core.Editor;
using NetStar.Plugin.CSharp;
using NetStar.Plugin.GitUtils;
using NetStar.Sdk;
using Xunit;

namespace NetStar.Tests;

public sealed class CSharpWave3FeaturesTests : IDisposable
{
    private readonly string _tempDir;

    public CSharpWave3FeaturesTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"netstar_w3_tests_{Guid.NewGuid():N}");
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
    public async Task StructuralSelectionProvider_BuildsExpandingAstChain()
    {
        const string code = """
            public class Demo
            {
                public int Add(int a, int b)
                {
                    return a + b;
                }
            }
            """;

        using var workspace = new CSharpWorkspaceService();
        var provider = new CSharpStructuralSelectionProvider(workspace);
        var doc = new TextDocument(code, "Demo.cs");
        var pos = code.IndexOf("a + b", StringComparison.Ordinal) + 1;

        var chain = await provider.GetSelectionChainAsync(doc, pos, pos, CancellationToken.None);

        Assert.True(chain.Count >= 4);
        for (var i = 1; i < chain.Count; i++)
        {
            Assert.True(chain[i].Length >= chain[i - 1].Length);
        }
    }

    [Fact]
    public async Task HierarchyRefactorings_ExtractBaseClassAndPullMemberUp()
    {
        var projDir = CreateProject("HierApp");
        var filePath = Path.Combine(projDir, "Models.cs");
        const string code = """
            namespace HierApp;

            public class Animal
            {
            }

            public class Dog : Animal
            {
                public void Speak() { }
            }

            public class Standalone
            {
            }
            """;

        File.WriteAllText(filePath, code);
        using var workspace = new CSharpWorkspaceService();
        workspace.SyncProjectContext(_tempDir);
        var provider = new CSharpCodeActionProvider(workspace);
        var doc = new TextDocument(code, filePath, "csharp");

        var standalonePos = code.IndexOf("Standalone", StringComparison.Ordinal) + 2;
        var baseActions = await provider.GetCodeActionsAsync(doc, standalonePos, CancellationToken.None);
        var extractBase = Assert.Single(baseActions, a => a.Title == "Extract base class 'StandaloneBase'");
        Assert.NotNull(extractBase.NewFilePath);
        Assert.Contains("public abstract class StandaloneBase", extractBase.NewFileContent);

        var speakPos = code.IndexOf("Speak", StringComparison.Ordinal) + 1;
        var pullActions = await provider.GetCodeActionsAsync(doc, speakPos, CancellationToken.None);
        var pullUp = Assert.Single(pullActions, a => a.Title == "Pull member 'Speak' up to 'Animal'");
        var updated = CSharpNamespaceHelper.ApplyEdits(code, pullUp.Edits);
        Assert.True(updated.IndexOf("public void Speak()", StringComparison.Ordinal) <
                    updated.IndexOf("public class Dog", StringComparison.Ordinal));
    }

    [Fact]
    public async Task RenameProvider_RenamesNamespaceAndUpdatesUsingsAcrossSolution()
    {
        var projDir = CreateProject("NsRenApp");
        var fileA = Path.Combine(projDir, "Svc.cs");
        var fileB = Path.Combine(projDir, "Use.cs");

        const string codeA = """
            namespace OldNs;

            public class Svc { }
            """;
        const string codeB = """
            using OldNs;

            namespace Other;

            public class Use
            {
                private readonly Svc _svc = new();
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
        var pos = codeA.IndexOf("OldNs", StringComparison.Ordinal) + 2;

        var result = await rename.RenameAsync(docA, pos, "NewNs", renameFile: false, CancellationToken.None);
        Assert.Null(result.ErrorMessage);

        var editA = Assert.Single(result.FileEdits, fe => fe.FilePath == fileA);
        Assert.Contains("namespace NewNs;", CSharpNamespaceHelper.ApplyEdits(codeA, editA.Edits));

        var editB = Assert.Single(result.FileEdits, fe => fe.FilePath == fileB);
        Assert.Contains("using NewNs;", CSharpNamespaceHelper.ApplyEdits(codeB, editB.Edits));
    }

    [Fact]
    public async Task SafeDeleteProvider_ComputesDeclarationDeleteEdits()
    {
        var projDir = CreateProject("SdEditApp");
        var fileA = Path.Combine(projDir, "Item.cs");
        const string code = """
            namespace SdEditApp;

            public class Item
            {
                public void DeadMethod() { }
            }
            """;

        File.WriteAllText(fileA, code);
        using var workspace = new CSharpWorkspaceService();
        workspace.SyncProjectContext(_tempDir);
        var provider = new CSharpSafeDeleteProvider(workspace);
        var doc = new TextDocument(code, fileA, "csharp");

        var check = await provider.CheckSafeDeleteAsync(doc, code.IndexOf("DeadMethod", StringComparison.Ordinal) + 2, CancellationToken.None);
        Assert.NotNull(check);
        Assert.True(check!.CanDeleteSafely);
        Assert.NotNull(check.DeleteEdits);
        var after = CSharpNamespaceHelper.ApplyEdits(code, check.DeleteEdits!);
        Assert.DoesNotContain("DeadMethod", after);
    }

    [Fact]
    public void LiveTemplates_EmitInteractiveTabStops()
    {
        var prop = CSharpLiveTemplates.TryExpand("    prop", 8);
        Assert.NotNull(prop);
        Assert.NotNull(prop!.TabStops);
        Assert.Equal(2, prop.TabStops!.Count);
        Assert.Equal("int", prop.NewText.Substring(prop.TabStops[0].OffsetInReplacement, prop.TabStops[0].Length));
        Assert.Equal("MyProperty", prop.NewText.Substring(prop.TabStops[1].OffsetInReplacement, prop.TabStops[1].Length));
    }

    [Fact]
    public void GitDiffProvider_ParsesAddedModifiedAndDeletedHunks()
    {
        const string diff = """
            @@ -3,0 +4,2 @@
            @@ -10,2 +12,2 @@
            @@ -20,1 +22,0 @@
            """;

        var markers = GitDiffProvider.ParseUnifiedDiff(diff);
        Assert.Contains(markers, m => m.Line == 4 && m.Kind == LineChangeKind.Added);
        Assert.Contains(markers, m => m.Line == 5 && m.Kind == LineChangeKind.Added);
        Assert.Contains(markers, m => m.Line == 12 && m.Kind == LineChangeKind.Modified);
        Assert.Contains(markers, m => m.Line == 13 && m.Kind == LineChangeKind.Modified);
        Assert.Contains(markers, m => m.Line == 22 && m.Kind == LineChangeKind.Deleted);
    }
}
