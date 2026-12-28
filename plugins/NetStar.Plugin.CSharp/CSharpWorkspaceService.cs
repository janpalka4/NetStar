using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using NetStar.Sdk;

namespace NetStar.Plugin.CSharp;

/// <summary>
/// Spravuje Roslyn <see cref="AdhocWorkspace"/> pro C# plugin.
/// Synchronizuje změněné dokumenty podle jejich ID/cesty a verze a poskytuje <see cref="SyntaxTree"/>
/// i <see cref="SemanticModel"/> pro zvýrazňování syntaxe, analýzu řešení a budoucí diagnostiku/completion.
/// </summary>
public sealed class CSharpWorkspaceService : IDisposable
{
    private readonly object _gate = new();
    private readonly AdhocWorkspace _workspace = new();
    private readonly ProjectId _projectId;
    private readonly DocumentId _implicitUsingsDocumentId;
    private DocumentId? _razorStubsDocumentId;
    private DocumentId? _xamlStubsDocumentId;
    private string? _solutionRoot;
    private IReadOnlyList<CompletionItem>? _cachedFrameworkComponents;
    private readonly IReadOnlyList<MetadataReference> _defaultReferences;
    private readonly HashSet<string> _defaultReferenceNames = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _additionalReferencePaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (DocumentId RoslynId, int Version)> _documentsById = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DocumentId> _documentsByPath = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<DocumentId, ProjectId> _fileBasedProjectByDocument = new();
    private readonly Dictionary<ProjectId, string> _fileBasedPackageKeyByProject = new();
    private readonly Dictionary<string, MetadataReference> _metadataReferenceCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly string? _nuGetPackagesRoot;
    private long _changeGeneration;
    private bool _disposed;

    public long ChangeGeneration => Interlocked.Read(ref _changeGeneration);

    private const string ImplicitUsingsSource = """
        global using System;
        global using System.Collections.Generic;
        global using System.IO;
        global using System.Linq;
        global using System.Net.Http;
        global using System.Threading;
        global using System.Threading.Tasks;
        """;

    private const string WebImplicitUsingsSource = """
        global using System;
        global using System.Collections.Generic;
        global using System.IO;
        global using System.Linq;
        global using System.Net.Http;
        global using System.Net.Http.Json;
        global using System.Threading;
        global using System.Threading.Tasks;
        global using Microsoft.AspNetCore.Builder;
        global using Microsoft.AspNetCore.Hosting;
        global using Microsoft.AspNetCore.Http;
        global using Microsoft.AspNetCore.Routing;
        global using Microsoft.Extensions.Configuration;
        global using Microsoft.Extensions.DependencyInjection;
        global using Microsoft.Extensions.Hosting;
        global using Microsoft.Extensions.Logging;
        """;

    public static CSharpParseOptions CreateParseOptions(bool enableFileBasedProgram = false)
    {
        var options = new CSharpParseOptions(LanguageVersion.Latest);
        return enableFileBasedProgram
            ? options.WithFeatures([new KeyValuePair<string, string>("FileBasedProgram", "true")])
            : options;
    }

    public bool IsStandaloneFileBasedProgram(string? filePath)
    {
        lock (_gate)
        {
            return IsStandaloneFileBasedProgram(filePath, _solutionRoot);
        }
    }

    /// <summary>
    /// Returns <c>true</c> when <paramref name="filePath"/> is a standalone C# file
    /// outside any MSBuild project (<c>*.csproj</c>, <c>*.fsproj</c>, <c>*.vbproj</c>).
    /// A <c>.sln</c>/<c>.slnx</c> file in a parent directory does not compile loose <c>.cs</c> files directly,
    /// so standalone scripts placed alongside a solution are still treated as file-based apps.
    /// </summary>
    public static bool IsStandaloneFileBasedProgram(string? filePath, string? solutionRoot)
    {
        if (!string.IsNullOrWhiteSpace(filePath) && Path.IsPathRooted(filePath))
        {
            var fullFilePath = NormalizePath(filePath);
            var dir = Path.GetDirectoryName(fullFilePath);
            while (!string.IsNullOrEmpty(dir))
            {
                if (DirectoryHasProjectFile(dir))
                {
                    return false;
                }

                var parent = Path.GetDirectoryName(dir);
                if (string.Equals(parent, dir, StringComparison.Ordinal))
                {
                    break;
                }

                dir = parent;
            }

            return true;
        }

        if (!string.IsNullOrWhiteSpace(solutionRoot) &&
            ProjectAssetsReferenceLoader.EnumerateProjectFiles(solutionRoot).Any())
        {
            return false;
        }

        return true;
    }

    private static bool DirectoryHasProjectFile(string directory)
    {
        try
        {
            if (!Directory.Exists(directory))
            {
                return false;
            }

            foreach (var entry in Directory.EnumerateFiles(directory))
            {
                var ext = Path.GetExtension(entry);
                if (ext.Equals(".csproj", StringComparison.OrdinalIgnoreCase)
                    || ext.Equals(".fsproj", StringComparison.OrdinalIgnoreCase)
                    || ext.Equals(".vbproj", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }
        catch
        {
            // Ignore unreadable directories.
        }

        return false;
    }

    public CSharpWorkspaceService() : this(nuGetPackagesRoot: null)
    {
    }

    public CSharpWorkspaceService(string? nuGetPackagesRoot)
    {
        _nuGetPackagesRoot = nuGetPackagesRoot;
        _projectId = ProjectId.CreateNewId("NetStar.CSharp.Analysis");
        _defaultReferences = CreateDefaultReferences();
        foreach (var reference in _defaultReferences)
        {
            if (reference is PortableExecutableReference pe && !string.IsNullOrEmpty(pe.FilePath))
            {
                _defaultReferenceNames.Add(Path.GetFileName(pe.FilePath));
            }
        }

        var projectInfo = ProjectInfo.Create(
            _projectId,
            VersionStamp.Create(),
            name: "NetStar.CSharp.Analysis",
            assemblyName: "NetStar.CSharp.Analysis",
            language: LanguageNames.CSharp,
            parseOptions: CreateParseOptions(enableFileBasedProgram: false),
            compilationOptions: new CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary,
                nullableContextOptions: NullableContextOptions.Enable),
            metadataReferences: _defaultReferences);

        _workspace.AddProject(projectInfo);

        // Standardní implicit usings z moderního .NET SDK, aby Roslyn dokázal
        // rozlišit typy jako Console, Task, List<T>, File, Path apod. i bez explicitního `using System;`.
        _implicitUsingsDocumentId = DocumentId.CreateNewId(_projectId, debugName: "__NetStarImplicitUsings.g.cs");
        var implicitUsingsInfo = DocumentInfo.Create(
            _implicitUsingsDocumentId,
            name: "__NetStarImplicitUsings.g.cs",
            loader: TextLoader.From(TextAndVersion.Create(
                SourceText.From(ImplicitUsingsSource),
                VersionStamp.Create())));
        _workspace.TryApplyChanges(_workspace.CurrentSolution.AddDocument(implicitUsingsInfo));
    }

    public string? SolutionRoot
    {
        get
        {
            lock (_gate)
            {
                return _solutionRoot;
            }
        }
    }

    public Solution CurrentSolution
    {
        get
        {
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                return _workspace.CurrentSolution;
            }
        }
    }

    public Document? GetDocumentByPath(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return null;
        }

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _documentsByPath.TryGetValue(filePath, out var id)
                ? _workspace.CurrentSolution.GetDocument(id)
                : null;
        }
    }

    public Document SyncDocument(IDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (_documentsById.TryGetValue(document.Id, out var existing))
            {
                var current = _workspace.CurrentSolution.GetDocument(existing.RoslynId);
                if (current is not null && existing.Version == document.Version)
                {
                    return current;
                }

                if (current is not null)
                {
                    return UpdateDocumentText(existing.RoslynId, document.Id, document.Version, document.GetText(), current);
                }
            }

            // Pokud už soubor do workspace nahrála analýza řešení, znovu ho použijeme.
            if (!string.IsNullOrWhiteSpace(document.FilePath) &&
                _documentsByPath.TryGetValue(NormalizePath(document.FilePath), out var existingByPath))
            {
                var current = _workspace.CurrentSolution.GetDocument(existingByPath);
                if (current is not null)
                {
                    return UpdateDocumentText(existingByPath, document.Id, document.Version, document.GetText(), current);
                }
            }

            return AddDocumentInternal(document.Id, document.FilePath, document.GetText(), document.Version);
        }
    }

    public Document SyncFileFromDisk(string filePath, string text)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            var normalized = NormalizePath(filePath);
            if (_documentsByPath.TryGetValue(normalized, out var roslynId))
            {
                var current = _workspace.CurrentSolution.GetDocument(roslynId);
                if (current is not null)
                {
                    var sourceText = SourceText.From(text);
                    var updated = _workspace.CurrentSolution.WithDocumentText(roslynId, sourceText);
                    if (_workspace.TryApplyChanges(updated))
                    {
                        Interlocked.Increment(ref _changeGeneration);
                        return _workspace.CurrentSolution.GetDocument(roslynId)!;
                    }

                    return current.WithText(sourceText);
                }
            }

            return AddDocumentInternal(documentKey: null, normalized, text, version: 0);
        }
    }

    public bool RemoveFileByPath(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return false;
        }

        lock (_gate)
        {
            if (_disposed)
            {
                return false;
            }

            var normalized = NormalizePath(filePath);
            if (!_documentsByPath.Remove(normalized, out var roslynId))
            {
                return false;
            }

            var staleKeys = _documentsById
                .Where(kvp => kvp.Value.RoslynId == roslynId)
                .Select(kvp => kvp.Key)
                .ToList();
            foreach (var key in staleKeys)
            {
                _documentsById.Remove(key);
            }

            var solution = RemoveDocumentFromSolution(_workspace.CurrentSolution, roslynId);
            _workspace.TryApplyChanges(solution);
            Interlocked.Increment(ref _changeGeneration);
            return true;
        }
    }

    public int RemoveFilesUnderDirectory(string directoryPath)
    {
        if (string.IsNullOrWhiteSpace(directoryPath))
        {
            return 0;
        }

        lock (_gate)
        {
            if (_disposed)
            {
                return 0;
            }

            var prefix = NormalizePath(directoryPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                         + Path.DirectorySeparatorChar;
            var toRemove = _documentsByPath
                .Where(kvp => kvp.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (toRemove.Count == 0)
            {
                return 0;
            }

            var removedIds = new HashSet<DocumentId>();
            var solution = _workspace.CurrentSolution;
            foreach (var (path, roslynId) in toRemove)
            {
                _documentsByPath.Remove(path);
                removedIds.Add(roslynId);
                solution = RemoveDocumentFromSolution(solution, roslynId);
            }

            var staleKeys = _documentsById
                .Where(kvp => removedIds.Contains(kvp.Value.RoslynId))
                .Select(kvp => kvp.Key)
                .ToList();
            foreach (var key in staleKeys)
            {
                _documentsById.Remove(key);
            }

            _workspace.TryApplyChanges(solution);
            Interlocked.Increment(ref _changeGeneration);
            return toRemove.Count;
        }
    }

    public void CloseDocument(string documentId)
    {
        if (string.IsNullOrEmpty(documentId))
        {
            return;
        }

        lock (_gate)
        {
            if (_disposed || !_documentsById.Remove(documentId, out var existing))
            {
                return;
            }

            var doc = _workspace.CurrentSolution.GetDocument(existing.RoslynId);
            if (doc?.FilePath is not null)
            {
                _documentsByPath.Remove(NormalizePath(doc.FilePath));
            }

            var solution = RemoveDocumentFromSolution(_workspace.CurrentSolution, existing.RoslynId);
            _workspace.TryApplyChanges(solution);
        }
    }

    /// <summary>
    /// Updates the Roslyn project's NuGet / external metadata references (skipping duplicates of
    /// core runtime assemblies already loaded from TPA to avoid CS0433 ambiguities).
    /// </summary>
    public void SetAdditionalReferences(IEnumerable<string> assemblyPaths)
    {
        ArgumentNullException.ThrowIfNull(assemblyPaths);

        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            var filtered = new List<string>();
            var seenNames = new HashSet<string>(_defaultReferenceNames, StringComparer.OrdinalIgnoreCase);
            foreach (var path in assemblyPaths)
            {
                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                {
                    continue;
                }

                var fileName = Path.GetFileName(path);
                if (!seenNames.Add(fileName))
                {
                    continue;
                }

                filtered.Add(path);
            }

            // Avoid unnecessary solution churn if the reference set didn't change.
            if (filtered.Count == _additionalReferencePaths.Count &&
                filtered.All(_additionalReferencePaths.Contains))
            {
                return;
            }

            var allRefs = new List<MetadataReference>(_defaultReferences.Count + filtered.Count);
            allRefs.AddRange(_defaultReferences);

            _additionalReferencePaths.Clear();
            _cachedFrameworkComponents = null;
            foreach (var path in filtered)
            {
                try
                {
                    allRefs.Add(MetadataReference.CreateFromFile(path));
                    _additionalReferencePaths.Add(path);
                }
                catch
                {
                    // Ignore unreadable assemblies.
                }
            }

            var updated = _workspace.CurrentSolution.WithProjectMetadataReferences(_projectId, allRefs);
            _workspace.TryApplyChanges(updated);
            Interlocked.Increment(ref _changeGeneration);
        }
    }

    public void SyncProjectContext(string? solutionRoot)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            _solutionRoot = solutionRoot;
            var useNullable = string.IsNullOrWhiteSpace(solutionRoot) ||
                              ProjectAssetsReferenceLoader.SolutionUsesNullable(solutionRoot);
            var targetNullable = useNullable ? NullableContextOptions.Enable : NullableContextOptions.Disable;
            var currentProject = _workspace.CurrentSolution.GetProject(_projectId);
            if (currentProject?.CompilationOptions is CSharpCompilationOptions csharpOpts &&
                csharpOpts.NullableContextOptions != targetNullable)
            {
                var updatedOptions = _workspace.CurrentSolution.WithProjectCompilationOptions(
                    _projectId,
                    csharpOpts.WithNullableContextOptions(targetNullable));
                _workspace.TryApplyChanges(updatedOptions);
            }

            var useImplicitUsings = string.IsNullOrWhiteSpace(solutionRoot) ||
                                    ProjectAssetsReferenceLoader.SolutionUsesImplicitUsings(solutionRoot);
            var useWebUsings = useImplicitUsings &&
                               !string.IsNullOrWhiteSpace(solutionRoot) &&
                               ProjectAssetsReferenceLoader.SolutionUsesWebSdk(solutionRoot);

            var usingsSource = !useImplicitUsings
                ? string.Empty
                : useWebUsings
                    ? WebImplicitUsingsSource
                    : ImplicitUsingsSource;
            var usingsText = SourceText.From(usingsSource);
            var updatedUsings = _workspace.CurrentSolution.WithDocumentText(_implicitUsingsDocumentId, usingsText);
            _workspace.TryApplyChanges(updatedUsings);

            // Synthesize partial class stubs for .razor components so Roslyn resolves
            // namespaces and component types (e.g. BlazorApp.Components.App) in .cs files.
            var stubsSource = string.IsNullOrWhiteSpace(solutionRoot)
                ? string.Empty
                : BuildRazorComponentStubs(solutionRoot);

            if (string.IsNullOrWhiteSpace(stubsSource))
            {
                if (_razorStubsDocumentId is not null)
                {
                    _workspace.TryApplyChanges(_workspace.CurrentSolution.RemoveDocument(_razorStubsDocumentId));
                    _razorStubsDocumentId = null;
                }
            }
            else if (_razorStubsDocumentId is null)
            {
                _razorStubsDocumentId = DocumentId.CreateNewId(_projectId, debugName: "__NetStarRazorStubs.g.cs");
                var stubInfo = DocumentInfo.Create(
                    _razorStubsDocumentId,
                    name: "__NetStarRazorStubs.g.cs",
                    loader: TextLoader.From(TextAndVersion.Create(
                        SourceText.From(stubsSource),
                        VersionStamp.Create())));
                _workspace.TryApplyChanges(_workspace.CurrentSolution.AddDocument(stubInfo));
            }
            else
            {
                _workspace.TryApplyChanges(_workspace.CurrentSolution.WithDocumentText(
                    _razorStubsDocumentId,
                    SourceText.From(stubsSource)));
            }

            // Synthesize partial class stubs for .axaml / .xaml code-behind files so Roslyn
            // resolves InitializeComponent() and x:Name / Name fields in files like MainWindow.axaml.cs.
            var compilation = _workspace.CurrentSolution.GetProject(_projectId)?.GetCompilationAsync().GetAwaiter().GetResult();
            var xamlStubsSource = string.IsNullOrWhiteSpace(solutionRoot)
                ? string.Empty
                : XamlCodeBehindStubGenerator.BuildStubsForSolution(solutionRoot, compilation);

            if (string.IsNullOrWhiteSpace(xamlStubsSource))
            {
                if (_xamlStubsDocumentId is not null)
                {
                    _workspace.TryApplyChanges(_workspace.CurrentSolution.RemoveDocument(_xamlStubsDocumentId));
                    _xamlStubsDocumentId = null;
                }
            }
            else if (_xamlStubsDocumentId is null)
            {
                _xamlStubsDocumentId = DocumentId.CreateNewId(_projectId, debugName: "__NetStarXamlStubs.g.cs");
                var xamlStubInfo = DocumentInfo.Create(
                    _xamlStubsDocumentId,
                    name: "__NetStarXamlStubs.g.cs",
                    loader: TextLoader.From(TextAndVersion.Create(
                        SourceText.From(xamlStubsSource),
                        VersionStamp.Create())));
                _workspace.TryApplyChanges(_workspace.CurrentSolution.AddDocument(xamlStubInfo));
            }
            else
            {
                _workspace.TryApplyChanges(_workspace.CurrentSolution.WithDocumentText(
                    _xamlStubsDocumentId,
                    SourceText.From(xamlStubsSource)));
            }
        }
    }

    public async Task<IReadOnlyList<CompletionItem>> GetRazorComponentsAsync(CancellationToken cancellationToken = default)
    {
        var results = new List<CompletionItem>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        string? root;
        IReadOnlyList<CompletionItem>? cachedFramework;
        Project? project;
        lock (_gate)
        {
            if (_disposed)
            {
                return [];
            }

            root = _solutionRoot;
            cachedFramework = _cachedFrameworkComponents;
            project = _workspace.CurrentSolution.GetProject(_projectId);
        }

        // 1. Project .razor components
        if (!string.IsNullOrWhiteSpace(root) && Directory.Exists(root))
        {
            foreach (var csproj in ProjectAssetsReferenceLoader.EnumerateProjectFiles(root))
            {
                var projectDir = Path.GetDirectoryName(csproj);
                if (string.IsNullOrWhiteSpace(projectDir) || !Directory.Exists(projectDir))
                {
                    continue;
                }

                var rootNs = ReadRootNamespace(csproj) ?? Path.GetFileNameWithoutExtension(csproj);
                foreach (var razorFile in Directory.EnumerateFiles(projectDir, "*.razor", SearchOption.AllDirectories))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var rel = Path.GetRelativePath(projectDir, razorFile);
                    if (rel.StartsWith("bin" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
                        rel.StartsWith("obj" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var name = Path.GetFileNameWithoutExtension(razorFile);
                    if (string.IsNullOrWhiteSpace(name) ||
                        name.StartsWith('_') ||
                        !char.IsLetter(name[0]) ||
                        !seen.Add(name))
                    {
                        continue;
                    }

                    var relDir = Path.GetDirectoryName(rel);
                    var ns = string.IsNullOrWhiteSpace(relDir)
                        ? rootNs
                        : $"{rootNs}.{relDir.Replace(Path.DirectorySeparatorChar, '.').Replace(Path.AltDirectorySeparatorChar, '.')}";

                    results.Add(new CompletionItem(name, name, $"Project component ({ns})", ns));
                }
            }
        }

        // 2. Framework & NuGet library components implementing IComponent
        if (cachedFramework is null && project is not null)
        {
            var compilation = await project.GetCompilationAsync(cancellationToken).ConfigureAwait(false);
            var discovered = DiscoverReferencedComponents(compilation, cancellationToken);
            lock (_gate)
            {
                if (!_disposed)
                {
                    _cachedFrameworkComponents = discovered;
                }
            }

            cachedFramework = discovered;
        }

        if (cachedFramework is not null)
        {
            foreach (var item in cachedFramework)
            {
                if (seen.Add(item.Label))
                {
                    results.Add(item);
                }
            }
        }

        return results;
    }

    private static IReadOnlyList<CompletionItem> DiscoverReferencedComponents(
        Compilation? compilation,
        CancellationToken cancellationToken)
    {
        if (compilation is null)
        {
            return [];
        }

        var iComponent = compilation.GetTypeByMetadataName("Microsoft.AspNetCore.Components.IComponent");
        if (iComponent is null)
        {
            return [];
        }

        var items = new List<CompletionItem>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var asm in compilation.SourceModule.ReferencedAssemblySymbols)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var asmName = asm.Name;
            // Fast skip for core BCL assemblies that cannot contain Razor components.
            if (asmName.StartsWith("System.", StringComparison.OrdinalIgnoreCase) ||
                asmName.Equals("mscorlib", StringComparison.OrdinalIgnoreCase) ||
                asmName.Equals("netstandard", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            CollectComponentsFromNamespace(asm.GlobalNamespace, iComponent, asmName, items, seen, cancellationToken);
        }

        return items;
    }

    private static void CollectComponentsFromNamespace(
        INamespaceSymbol ns,
        INamedTypeSymbol iComponent,
        string asmName,
        List<CompletionItem> items,
        HashSet<string> seen,
        CancellationToken cancellationToken)
    {
        foreach (var type in ns.GetTypeMembers())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (type.DeclaredAccessibility == Accessibility.Public &&
                type.TypeKind == TypeKind.Class &&
                !type.IsAbstract &&
                type.AllInterfaces.Any(i => SymbolEqualityComparer.Default.Equals(i, iComponent)))
            {
                var name = type.Name;
                if (seen.Add(name))
                {
                    var nsName = type.ContainingNamespace.IsGlobalNamespace
                        ? null
                        : type.ContainingNamespace.ToDisplayString();
                    items.Add(new CompletionItem(name, name, $"Component ({asmName})", nsName));
                }
            }
        }

        foreach (var childNs in ns.GetNamespaceMembers())
        {
            CollectComponentsFromNamespace(childNs, iComponent, asmName, items, seen, cancellationToken);
        }
    }

    private static string BuildRazorComponentStubs(string solutionRoot)
    {
        var sb = new System.Text.StringBuilder();
        var seenTypes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var csproj in ProjectAssetsReferenceLoader.EnumerateProjectFiles(solutionRoot))
        {
            var projectDir = Path.GetDirectoryName(csproj);
            if (string.IsNullOrWhiteSpace(projectDir) || !Directory.Exists(projectDir))
            {
                continue;
            }

            var rootNamespace = ReadRootNamespace(csproj) ?? Path.GetFileNameWithoutExtension(csproj);
            if (string.IsNullOrWhiteSpace(rootNamespace))
            {
                continue;
            }

            foreach (var razorFile in Directory.EnumerateFiles(projectDir, "*.razor", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(projectDir, razorFile);
                if (rel.StartsWith("bin" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
                    rel.StartsWith("obj" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var fileName = Path.GetFileNameWithoutExtension(razorFile);
                if (string.IsNullOrWhiteSpace(fileName) ||
                    fileName.StartsWith('_') ||
                    !char.IsLetter(fileName[0]) ||
                    fileName.Any(c => !char.IsLetterOrDigit(c) && c != '_'))
                {
                    continue;
                }

                var relDir = Path.GetDirectoryName(rel);
                var ns = string.IsNullOrWhiteSpace(relDir)
                    ? rootNamespace
                    : $"{rootNamespace}.{relDir.Replace(Path.DirectorySeparatorChar, '.').Replace(Path.AltDirectorySeparatorChar, '.')}";

                if (!seenTypes.Add($"{ns}.{fileName}"))
                {
                    continue;
                }

                sb.AppendLine($"namespace {ns}");
                sb.AppendLine("{");
                sb.AppendLine($"    public partial class {fileName} : global::Microsoft.AspNetCore.Components.ComponentBase {{ }}");
                sb.AppendLine("}");
            }
        }

        return sb.ToString();
    }

    private static string? ReadRootNamespace(string csprojPath)
    {
        try
        {
            var text = File.ReadAllText(csprojPath);
            var start = text.IndexOf("<RootNamespace>", StringComparison.OrdinalIgnoreCase);
            if (start < 0)
            {
                return null;
            }

            start += "<RootNamespace>".Length;
            var end = text.IndexOf("</RootNamespace>", start, StringComparison.OrdinalIgnoreCase);
            if (end <= start)
            {
                return null;
            }

            var val = text[start..end].Trim();
            return string.IsNullOrWhiteSpace(val) ? null : val;
        }
        catch
        {
            return null;
        }
    }

    public void ClearDocuments()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            var solution = _workspace.CurrentSolution;
            var project = solution.GetProject(_projectId);
            if (project is not null)
            {
                foreach (var docId in project.DocumentIds.ToList())
                {
                    if (docId == _implicitUsingsDocumentId)
                    {
                        continue;
                    }

                    solution = solution.RemoveDocument(docId);
                }
            }

            foreach (var fbProjectId in _fileBasedProjectByDocument.Values.Distinct().ToList())
            {
                if (solution.ContainsProject(fbProjectId))
                {
                    solution = solution.RemoveProject(fbProjectId);
                }
            }

            _fileBasedProjectByDocument.Clear();
            _fileBasedPackageKeyByProject.Clear();
            _workspace.TryApplyChanges(solution);

            _documentsById.Clear();
            _documentsByPath.Clear();
            Interlocked.Increment(ref _changeGeneration);
        }
    }

    public Task<SyntaxTree?> GetSyntaxTreeAsync(IDocument document, CancellationToken cancellationToken)
    {
        var roslynDocument = SyncDocument(document);
        return roslynDocument.GetSyntaxTreeAsync(cancellationToken);
    }

    public Task<SemanticModel?> GetSemanticModelAsync(IDocument document, CancellationToken cancellationToken)
    {
        var roslynDocument = SyncDocument(document);
        return roslynDocument.GetSemanticModelAsync(cancellationToken);
    }

    private bool ShouldUseFileBasedProgram(string? filePath, string text) =>
        IsStandaloneFileBasedProgram(filePath, _solutionRoot) && HasFileBasedDirective(text);

    private static bool HasFileBasedDirective(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        var i = 0;
        var length = text.Length;
        while (i < length)
        {
            while (i < length && text[i] is ' ' or '\t')
            {
                i++;
            }

            if (i + 1 < length && text[i] == '#' && text[i + 1] == ':')
            {
                return true;
            }

            while (i < length && text[i] is not '\n' and not '\r')
            {
                i++;
            }

            while (i < length && text[i] is '\n' or '\r')
            {
                i++;
            }
        }

        return false;
    }

    private Document UpdateDocumentText(
        DocumentId roslynId,
        string documentKey,
        int version,
        string text,
        Document fallback)
    {
        var isCurrentlyFileBased = _fileBasedProjectByDocument.ContainsKey(roslynId);
        var shouldBeFileBased = ShouldUseFileBasedProgram(fallback.FilePath, text);
        if (isCurrentlyFileBased != shouldBeFileBased)
        {
            var filePath = fallback.FilePath;
            var solution = RemoveDocumentFromSolution(_workspace.CurrentSolution, roslynId);
            if (!string.IsNullOrWhiteSpace(filePath))
            {
                _documentsByPath.Remove(NormalizePath(filePath));
            }

            _documentsById.Remove(documentKey);
            _workspace.TryApplyChanges(solution);
            return AddDocumentInternal(documentKey, filePath, text, version);
        }

        var updatedText = SourceText.From(text);
        var updatedSolution = _workspace.CurrentSolution.WithDocumentText(roslynId, updatedText);
        if (isCurrentlyFileBased && _fileBasedProjectByDocument.TryGetValue(roslynId, out var fbProjectId))
        {
            var newPackageKey = ComputeFileBasedPackageKey(text);
            if (!_fileBasedPackageKeyByProject.TryGetValue(fbProjectId, out var existingKey) ||
                !string.Equals(existingKey, newPackageKey, StringComparison.Ordinal))
            {
                var updatedRefs = BuildFileBasedMetadataReferences(text);
                updatedSolution = updatedSolution.WithProjectMetadataReferences(fbProjectId, updatedRefs);
                _fileBasedPackageKeyByProject[fbProjectId] = newPackageKey;
            }
        }

        if (_workspace.TryApplyChanges(updatedSolution))
        {
            _documentsById[documentKey] = (roslynId, version);
            Interlocked.Increment(ref _changeGeneration);
            return _workspace.CurrentSolution.GetDocument(roslynId)!;
        }

        return fallback.WithText(updatedText);
    }

    private Solution RemoveDocumentFromSolution(Solution solution, DocumentId roslynId)
    {
        if (_fileBasedProjectByDocument.Remove(roslynId, out var fbProjectId))
        {
            _fileBasedPackageKeyByProject.Remove(fbProjectId);
            if (solution.ContainsProject(fbProjectId))
            {
                return solution.RemoveProject(fbProjectId);
            }
        }

        return solution.ContainsDocument(roslynId)
            ? solution.RemoveDocument(roslynId)
            : solution;
    }

    private static string ComputeFileBasedPackageKey(string sourceText)
    {
        var directives = FileBasedPackageReferenceResolver.ParsePackageDirectives(sourceText);
        if (directives.Count == 0)
        {
            return string.Empty;
        }

        return string.Join(";", directives.Select(d => $"{d.Id.ToLowerInvariant()}@{d.Version?.ToLowerInvariant() ?? "*"}"));
    }

    private IReadOnlyList<MetadataReference> BuildFileBasedMetadataReferences(string sourceText)
    {
        var dllPaths = FileBasedPackageReferenceResolver.ResolveReferenceAssemblies(sourceText, _nuGetPackagesRoot);
        if (dllPaths.Count == 0)
        {
            return _defaultReferences;
        }

        var refs = new List<MetadataReference>(_defaultReferences.Count + dllPaths.Count);
        refs.AddRange(_defaultReferences);
        var seenNames = new HashSet<string>(_defaultReferenceNames, StringComparer.OrdinalIgnoreCase);

        foreach (var path in dllPaths)
        {
            var fileName = Path.GetFileName(path);
            if (!seenNames.Add(fileName))
            {
                continue;
            }

            if (!_metadataReferenceCache.TryGetValue(path, out var metadataRef))
            {
                try
                {
                    metadataRef = MetadataReference.CreateFromFile(path);
                    _metadataReferenceCache[path] = metadataRef;
                }
                catch
                {
                    continue;
                }
            }

            refs.Add(metadataRef);
        }

        return refs;
    }

    private Document AddDocumentInternal(string? documentKey, string? filePath, string text, int version)
    {
        var isFileBased = ShouldUseFileBasedProgram(filePath, text);
        var normalizedPath = string.IsNullOrWhiteSpace(filePath) ? null : NormalizePath(filePath);
        ProjectId targetProjectId;
        string? fileBasedPackageKey = null;
        var solution = _workspace.CurrentSolution;

        if (isFileBased)
        {
            targetProjectId = ProjectId.CreateNewId("NetStar.CSharp.FileBased");
            fileBasedPackageKey = ComputeFileBasedPackageKey(text);
            var fbReferences = BuildFileBasedMetadataReferences(text);
            var fbProjectInfo = ProjectInfo.Create(
                targetProjectId,
                VersionStamp.Create(),
                name: "NetStar.CSharp.FileBased",
                assemblyName: "NetStar.CSharp.FileBased",
                language: LanguageNames.CSharp,
                parseOptions: CreateParseOptions(enableFileBasedProgram: true),
                compilationOptions: new CSharpCompilationOptions(
                    OutputKind.ConsoleApplication,
                    nullableContextOptions: NullableContextOptions.Enable),
                metadataReferences: fbReferences);

            solution = solution.AddProject(fbProjectInfo);

            var usingsDocId = DocumentId.CreateNewId(targetProjectId, debugName: "__NetStarFileBasedImplicitUsings.g.cs");
            var usingsInfo = DocumentInfo.Create(
                usingsDocId,
                name: "__NetStarFileBasedImplicitUsings.g.cs",
                loader: TextLoader.From(TextAndVersion.Create(
                    SourceText.From(ImplicitUsingsSource),
                    VersionStamp.Create())));
            solution = solution.AddDocument(usingsInfo);
        }
        else
        {
            targetProjectId = _projectId;
        }

        var roslynId = DocumentId.CreateNewId(targetProjectId, debugName: filePath);
        var fileName = string.IsNullOrWhiteSpace(filePath)
            ? $"{documentKey ?? roslynId.Id.ToString("N")}.cs"
            : Path.GetFileName(filePath);

        var documentInfo = DocumentInfo.Create(
            roslynId,
            name: fileName,
            loader: TextLoader.From(TextAndVersion.Create(
                SourceText.From(text),
                VersionStamp.Create(),
                normalizedPath)),
            filePath: normalizedPath);

        var addedSolution = solution.AddDocument(documentInfo);
        _workspace.TryApplyChanges(addedSolution);
        Interlocked.Increment(ref _changeGeneration);

        if (isFileBased)
        {
            _fileBasedProjectByDocument[roslynId] = targetProjectId;
            _fileBasedPackageKeyByProject[targetProjectId] = fileBasedPackageKey ?? string.Empty;
        }

        if (!string.IsNullOrEmpty(documentKey))
        {
            _documentsById[documentKey] = (roslynId, version);
        }

        if (!string.IsNullOrEmpty(normalizedPath))
        {
            _documentsByPath[normalizedPath] = roslynId;
        }

        return _workspace.CurrentSolution.GetDocument(roslynId)!;
    }

    private static string NormalizePath(string path)
    {
        try
        {
            return Path.GetFullPath(path);
        }
        catch
        {
            return path;
        }
    }

    private static IReadOnlyList<MetadataReference> CreateDefaultReferences()
    {
        var refs = new List<MetadataReference>();
        var tpa = AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") as string;
        if (!string.IsNullOrEmpty(tpa))
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var path in tpa.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                var name = Path.GetFileName(path);
                if (!IsCoreRuntimeAssembly(name) || !seen.Add(path) || !File.Exists(path))
                {
                    continue;
                }

                try
                {
                    refs.Add(MetadataReference.CreateFromFile(path));
                }
                catch
                {
                    // Ignoruj nečitelné sestavení.
                }
            }
        }

        if (refs.Count == 0)
        {
            var corePath = typeof(object).Assembly.Location;
            if (!string.IsNullOrEmpty(corePath) && File.Exists(corePath))
            {
                refs.Add(MetadataReference.CreateFromFile(corePath));
            }
        }

        return refs;
    }

    private static bool IsCoreRuntimeAssembly(string fileName) =>
        fileName.StartsWith("System.", StringComparison.OrdinalIgnoreCase)
        || fileName.Equals("netstandard.dll", StringComparison.OrdinalIgnoreCase)
        || fileName.Equals("mscorlib.dll", StringComparison.OrdinalIgnoreCase);

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _documentsById.Clear();
            _documentsByPath.Clear();
            _fileBasedProjectByDocument.Clear();
            _fileBasedPackageKeyByProject.Clear();
            _metadataReferenceCache.Clear();
            Interlocked.Increment(ref _changeGeneration);
            _workspace.Dispose();
        }
    }
}
