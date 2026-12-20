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
    private readonly IReadOnlyList<MetadataReference> _defaultReferences;
    private readonly HashSet<string> _defaultReferenceNames = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _additionalReferencePaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (DocumentId RoslynId, int Version)> _documentsById = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DocumentId> _documentsByPath = new(StringComparer.OrdinalIgnoreCase);
    private bool _disposed;

    private const string ImplicitUsingsSource = """
        global using System;
        global using System.Collections.Generic;
        global using System.IO;
        global using System.Linq;
        global using System.Net.Http;
        global using System.Threading;
        global using System.Threading.Tasks;
        """;

    public CSharpWorkspaceService()
    {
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
            parseOptions: new CSharpParseOptions(LanguageVersion.Latest),
            compilationOptions: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary),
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
                        return _workspace.CurrentSolution.GetDocument(roslynId)!;
                    }

                    return current.WithText(sourceText);
                }
            }

            return AddDocumentInternal(documentKey: null, normalized, text, version: 0);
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

            var solution = _workspace.CurrentSolution.RemoveDocument(existing.RoslynId);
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

            var project = _workspace.CurrentSolution.GetProject(_projectId);
            if (project is not null)
            {
                var solution = _workspace.CurrentSolution;
                foreach (var docId in project.DocumentIds.ToList())
                {
                    if (docId == _implicitUsingsDocumentId)
                    {
                        continue;
                    }

                    solution = solution.RemoveDocument(docId);
                }

                _workspace.TryApplyChanges(solution);
            }

            _documentsById.Clear();
            _documentsByPath.Clear();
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

    private Document UpdateDocumentText(
        DocumentId roslynId,
        string documentKey,
        int version,
        string text,
        Document fallback)
    {
        var updatedText = SourceText.From(text);
        var updatedSolution = _workspace.CurrentSolution.WithDocumentText(roslynId, updatedText);
        if (_workspace.TryApplyChanges(updatedSolution))
        {
            _documentsById[documentKey] = (roslynId, version);
            return _workspace.CurrentSolution.GetDocument(roslynId)!;
        }

        return fallback.WithText(updatedText);
    }

    private Document AddDocumentInternal(string? documentKey, string? filePath, string text, int version)
    {
        var roslynId = DocumentId.CreateNewId(_projectId, debugName: filePath);
        var fileName = string.IsNullOrWhiteSpace(filePath)
            ? $"{documentKey ?? roslynId.Id.ToString("N")}.cs"
            : Path.GetFileName(filePath);

        var normalizedPath = string.IsNullOrWhiteSpace(filePath) ? null : NormalizePath(filePath);
        var documentInfo = DocumentInfo.Create(
            roslynId,
            name: fileName,
            loader: TextLoader.From(TextAndVersion.Create(
                SourceText.From(text),
                VersionStamp.Create(),
                normalizedPath)),
            filePath: normalizedPath);

        var addedSolution = _workspace.CurrentSolution.AddDocument(documentInfo);
        _workspace.TryApplyChanges(addedSolution);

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
            _workspace.Dispose();
        }
    }
}
