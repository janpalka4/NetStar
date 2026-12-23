using NetStar.Core.Caching;
using NetStar.Core.Editor;
using NetStar.Core.Tasks;
using NetStar.Plugin.CSharp;
using NetStar.Sdk;
using Xunit;

namespace NetStar.Tests;

public sealed class CSharpSolutionAnalysisTests : IDisposable
{
    private readonly string _tempDir;

    public CSharpSolutionAnalysisTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"netstar-roslyn-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public void SolutionFingerprint_ChangesOnCsprojChange_NotOnCsChange()
    {
        var csprojPath = Path.Combine(_tempDir, "App.csproj");
        var csPath = Path.Combine(_tempDir, "Program.cs");
        File.WriteAllText(csprojPath, "<Project Sdk=\"Microsoft.NET.Sdk\"></Project>");
        File.WriteAllText(csPath, "class Program {}");

        var fp1 = CSharpAnalysisCache.ComputeSolutionFingerprint(_tempDir);

        File.WriteAllText(csPath, "class Program { void Main() {} }");
        var fp2 = CSharpAnalysisCache.ComputeSolutionFingerprint(_tempDir);
        Assert.Equal(fp1, fp2);

        File.WriteAllText(csprojPath, "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><Nullable>enable</Nullable></PropertyGroup></Project>");
        var fp3 = CSharpAnalysisCache.ComputeSolutionFingerprint(_tempDir);
        Assert.NotEqual(fp1, fp3);
    }

    [Fact]
    public async Task Analyzer_CachesFiles_AndPerformsIncrementalInvalidation()
    {
        File.WriteAllText(Path.Combine(_tempDir, "App.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\"></Project>");
        var fileA = Path.Combine(_tempDir, "A.cs");
        var fileB = Path.Combine(_tempDir, "B.cs");
        File.WriteAllText(fileA, "public class Alpha { public void Run() {} }");
        File.WriteAllText(fileB, "public class Beta { public int GetValue() => 1; }");

        var cacheService = new CacheService(_tempDir);
        var pluginCache = cacheService.GetPluginCache("netstar.plugin.csharp");
        var analysisCache = new CSharpAnalysisCache(pluginCache);
        var tasks = new BackgroundTaskService();
        var taskHistory = new List<BackgroundTaskInfo>();
        tasks.TasksChanged += (_, list) => taskHistory.AddRange(list);

        using var workspace = new CSharpWorkspaceService();
        var semantic = new CSharpSemanticHighlightProvider(workspace);
        var invalidatedCount = 0;
        semantic.HighlightsInvalidated += (_, _) => invalidatedCount++;

        using var analyzer = new CSharpSolutionAnalyzer(workspace, analysisCache, tasks, semantic);

        // První běh: analyzují se oba soubory.
        await analyzer.AnalyzeAsync(_tempDir);
        Assert.True(analyzer.IsAnalysisCompleted);
        Assert.True(semantic.EnableSemanticClassification);
        Assert.Equal(2, analyzer.LastAnalyzedFileCount);
        Assert.Equal(0, analyzer.LastCacheHitCount);
        Assert.Equal(1, invalidatedCount);
        Assert.Empty(tasks.ActiveTasks);
        Assert.Contains(taskHistory, t => t.Id == CSharpSolutionAnalyzer.TaskId && t.Total == 2);
        Assert.True(File.Exists(Path.Combine(pluginCache.CacheDirectory, CSharpAnalysisCache.ManifestKey)));

        // Druhý běh beze změny: 100% cache hit.
        await analyzer.AnalyzeAsync(_tempDir);
        Assert.Equal(0, analyzer.LastAnalyzedFileCount);
        Assert.Equal(2, analyzer.LastCacheHitCount);

        // Změna jednoho souboru: inkrementálně se přepočítá jen A.cs.
        File.WriteAllText(fileA, "public class Alpha { public void Run() {} public void Stop() {} }");
        await analyzer.AnalyzeAsync(_tempDir);
        Assert.Equal(1, analyzer.LastAnalyzedFileCount);
        Assert.Equal(1, analyzer.LastCacheHitCount);
    }

    [Fact]
    public async Task Analyzer_ClearCacheCommand_InvalidatesAndRebuilds()
    {
        File.WriteAllText(Path.Combine(_tempDir, "App.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\"></Project>");
        File.WriteAllText(Path.Combine(_tempDir, "One.cs"), "public class One {}");

        var cacheService = new CacheService(_tempDir);
        var invalidated = false;
        cacheService.CacheInvalidated += (_, _) => invalidated = true;

        var pluginCache = cacheService.GetPluginCache("netstar.plugin.csharp");
        await pluginCache.WriteAsync("manifest.json", System.Text.Encoding.UTF8.GetBytes("{}"));

        var cmd = new ClearCacheCommand(cacheService);
        Assert.Equal("netstar.cache.clearAndReload", cmd.Id);
        await cmd.ExecuteAsync();

        Assert.True(invalidated);
        Assert.False(Directory.Exists(pluginCache.CacheDirectory));
    }

    [Fact]
    public async Task ExtendedSemanticHighlighter_HighlightsTypesConstructorsAndMethodCalls()
    {
        const string code = """
            public interface IRunner
            {
                void Execute();
            }

            public class Worker : IRunner
            {
                public Worker() { }
                public void Execute()
                {
                    Helper();
                }

                private void Helper() { }
            }
            """;

        using var workspace = new CSharpWorkspaceService();
        var provider = new CSharpSemanticHighlightProvider(workspace)
        {
            EnableSemanticClassification = true
        };
        var doc = new TextDocument(code, "Worker.cs");
        var result = await provider.GetHighlightsAsync(doc, CancellationToken.None);

        string Slice(HighlightSpan s) => code.Substring(s.Start, s.Length);

        Assert.Contains(result.Spans, s => s.Classification == HighlightClassifications.Type && Slice(s) == "IRunner");
        Assert.Contains(result.Spans, s => s.Classification == HighlightClassifications.Type && Slice(s) == "Worker");
        Assert.Contains(result.Spans, s => s.Classification == HighlightClassifications.Method && Slice(s) == "Execute");
        Assert.Contains(result.Spans, s => s.Classification == HighlightClassifications.Method && Slice(s) == "Helper");
        Assert.Contains(result.Spans, s => s.Classification == HighlightClassifications.Method && Slice(s) == "Worker");
    }

    [Fact]
    public async Task ExtendedSemanticHighlighter_HighlightsConsoleAndBclTypes_WithImplicitUsings()
    {
        const string code = """
            public class Program
            {
                public static void Main()
                {
                    Console.WriteLine("Hello");
                    var items = new List<string>();
                }
            }
            """;

        using var workspace = new CSharpWorkspaceService();
        var provider = new CSharpSemanticHighlightProvider(workspace)
        {
            EnableSemanticClassification = true
        };
        var doc = new TextDocument(code, "Program.cs");
        var result = await provider.GetHighlightsAsync(doc, CancellationToken.None);

        string Slice(HighlightSpan s) => code.Substring(s.Start, s.Length);

        Assert.Contains(result.Spans, s => s.Classification == HighlightClassifications.Type && Slice(s) == "Console");
        Assert.Contains(result.Spans, s => s.Classification == HighlightClassifications.Method && Slice(s) == "WriteLine");
        Assert.Contains(result.Spans, s => s.Classification == HighlightClassifications.Type && Slice(s) == "List");
    }

    [Fact]
    public async Task Analyzer_ApplyFileChangesAsync_SyncsCreatedChangedRenamedAndDeletedFiles()
    {
        File.WriteAllText(Path.Combine(_tempDir, "App.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\"></Project>");
        var existingPath = Path.Combine(_tempDir, "Consumer.cs");
        File.WriteAllText(existingPath, "public class Consumer { public Helper Create() => new Helper(); }");

        using var workspace = new CSharpWorkspaceService();
        var semantic = new CSharpSemanticHighlightProvider(workspace);
        var diagnosticProvider = new CSharpDiagnosticProvider(workspace);
        var invalidatedCount = 0;
        semantic.HighlightsInvalidated += (_, _) => invalidatedCount++;

        using var analyzer = new CSharpSolutionAnalyzer(workspace, cache: null, tasks: null, semantic, diagnosticProvider);
        await analyzer.AnalyzeAsync(_tempDir);

        // Before Helper.cs is created, Consumer.cs has a CS0246 missing type error.
        var consumerDoc = new TextDocument(File.ReadAllText(existingPath), existingPath);
        var beforeDiags = await diagnosticProvider.GetDiagnosticsAsync(consumerDoc, CancellationToken.None);
        Assert.Contains(beforeDiags.Diagnostics, d => d.Severity == DiagnosticSeverity.Error && d.Message.Contains("Helper"));

        // External tool creates Helper.cs on disk; ApplyFileChangesAsync loads it into AdhocWorkspace.
        var helperPath = Path.Combine(_tempDir, "Helper.cs");
        await File.WriteAllTextAsync(helperPath, "public class Helper { }");
        invalidatedCount = 0;

        await analyzer.ApplyFileChangesAsync(
            _tempDir,
            [new WorkspaceFileChange(WorkspaceFileChangeKind.Created, helperPath)]);

        Assert.NotNull(workspace.GetDocumentByPath(helperPath));
        Assert.Equal(1, invalidatedCount);

        var afterCreateDiags = await diagnosticProvider.GetDiagnosticsAsync(consumerDoc, CancellationToken.None);
        Assert.DoesNotContain(afterCreateDiags.Diagnostics, d => d.Severity == DiagnosticSeverity.Error && d.Message.Contains("Helper"));

        // Rename Helper.cs -> HelperRenamed.cs
        var renamedPath = Path.Combine(_tempDir, "HelperRenamed.cs");
        File.Move(helperPath, renamedPath);
        await analyzer.ApplyFileChangesAsync(
            _tempDir,
            [new WorkspaceFileChange(WorkspaceFileChangeKind.Renamed, renamedPath, helperPath)]);

        Assert.Null(workspace.GetDocumentByPath(helperPath));
        Assert.NotNull(workspace.GetDocumentByPath(renamedPath));

        // Delete HelperRenamed.cs
        File.Delete(renamedPath);
        await analyzer.ApplyFileChangesAsync(
            _tempDir,
            [new WorkspaceFileChange(WorkspaceFileChangeKind.Deleted, renamedPath)]);

        Assert.Null(workspace.GetDocumentByPath(renamedPath));
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }
}
