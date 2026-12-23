using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.FindSymbols;
using NetStar.Sdk;

namespace NetStar.Plugin.CSharp;

/// <summary>
/// Cross-file C# symbol rename provider (Visual Studio: <c>Ctrl+R, Ctrl+R</c> / <c>F2</c>).
/// Uses Roslyn's <see cref="SymbolFinder.FindReferencesAsync(ISymbol, Solution, CancellationToken)"/>
/// to compute exact, non-overlapping text edits across all workspace documents, with optional file rename
/// when renaming a top-level type matching its file name.
/// </summary>
public sealed class CSharpRenameProvider : IRenameProvider
{
    private readonly CSharpWorkspaceService _workspaceService;

    public CSharpRenameProvider(CSharpWorkspaceService workspaceService)
    {
        _workspaceService = workspaceService ?? throw new ArgumentNullException(nameof(workspaceService));
    }

    public static bool IsValidCSharpIdentifier(string? name) =>
        !string.IsNullOrWhiteSpace(name) &&
        SyntaxFacts.IsValidIdentifier(name) &&
        !SyntaxFacts.IsKeywordKind(SyntaxFacts.GetKeywordKind(name));

    public async Task<RenameTarget?> PrepareRenameAsync(
        IDocument document,
        int position,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        cancellationToken.ThrowIfCancellationRequested();

        var roslynDoc = _workspaceService.SyncDocument(document);
        var (symbol, token) = await ResolveRenameableSymbolAsync(roslynDoc, position, cancellationToken).ConfigureAwait(false);
        if (symbol is null || token is null)
        {
            return null;
        }

        var supportsFileRename = CanRenameFileForSymbol(symbol, document.FilePath);
        var solution = _workspaceService.CurrentSolution;
        var refs = await SymbolFinder.FindReferencesAsync(symbol, solution, cancellationToken).ConfigureAwait(false);

        var fileSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var count = 0;

        foreach (var loc in symbol.Locations)
        {
            if (loc.IsInSource && loc.SourceTree?.FilePath is { } path)
            {
                fileSet.Add(path);
                count++;
            }
        }

        foreach (var r in refs)
        {
            foreach (var loc in r.Locations)
            {
                if (loc.Location.IsInSource && loc.Document.FilePath is { } path)
                {
                    fileSet.Add(path);
                    count++;
                }
            }
        }

        return new RenameTarget(
            symbol.Name,
            symbol.Kind.ToString(),
            token.Value.SpanStart,
            token.Value.Span.Length,
            supportsFileRename,
            document.FilePath,
            Math.Max(1, count),
            Math.Max(1, fileSet.Count));
    }

    public async Task<RenameResult> RenameAsync(
        IDocument document,
        int position,
        string newName,
        bool renameFile,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        cancellationToken.ThrowIfCancellationRequested();

        if (!IsValidCSharpIdentifier(newName))
        {
            return new RenameResult([], ErrorMessage: $"'{newName}' is not a valid C# identifier.");
        }

        var roslynDoc = _workspaceService.SyncDocument(document);
        var (symbol, _) = await ResolveRenameableSymbolAsync(roslynDoc, position, cancellationToken).ConfigureAwait(false);
        if (symbol is null)
        {
            return new RenameResult([], ErrorMessage: "No renameable symbol found at the cursor position.");
        }

        if (string.Equals(symbol.Name, newName, StringComparison.Ordinal))
        {
            return new RenameResult([]);
        }

        var solution = _workspaceService.CurrentSolution;
        if (symbol is INamespaceSymbol nsSymbol)
        {
            return await RenameNamespaceAcrossSolutionAsync(nsSymbol, newName, solution, cancellationToken).ConfigureAwait(false);
        }

        var referencedSymbols = await SymbolFinder.FindReferencesAsync(symbol, solution, cancellationToken).ConfigureAwait(false);

        var spansByFile = new Dictionary<string, HashSet<(int Start, int Length)>>(StringComparer.OrdinalIgnoreCase);
        void AddSpan(string? filePath, int start, int length)
        {
            if (string.IsNullOrWhiteSpace(filePath) || length <= 0)
            {
                return;
            }

            if (!spansByFile.TryGetValue(filePath, out var set))
            {
                set = [];
                spansByFile[filePath] = set;
            }

            set.Add((start, length));
        }

        // Include symbol declarations (constructors and destructors share the type's identifier).
        foreach (var loc in symbol.Locations)
        {
            if (!loc.IsInSource || loc.SourceTree is null)
            {
                continue;
            }

            var path = loc.SourceTree.FilePath;
            if (string.IsNullOrWhiteSpace(path))
            {
                path = document.FilePath ?? string.Empty;
            }

            AddSpan(path, loc.SourceSpan.Start, loc.SourceSpan.Length);
        }

        if (symbol is INamedTypeSymbol namedType)
        {
            foreach (var ctor in namedType.Constructors)
            {
                if (ctor.IsImplicitlyDeclared)
                {
                    continue;
                }

                foreach (var loc in ctor.Locations)
                {
                    if (loc.IsInSource && loc.SourceTree is not null)
                    {
                        AddSpan(loc.SourceTree.FilePath, loc.SourceSpan.Start, loc.SourceSpan.Length);
                    }
                }
            }

            foreach (var dtor in namedType.GetMembers().OfType<IMethodSymbol>().Where(m => m.MethodKind == MethodKind.Destructor))
            {
                foreach (var loc in dtor.Locations)
                {
                    if (loc.IsInSource && loc.SourceTree is not null)
                    {
                        AddSpan(loc.SourceTree.FilePath, loc.SourceSpan.Start, loc.SourceSpan.Length);
                    }
                }
            }
        }

        // Include all references across the solution.
        foreach (var refGroup in referencedSymbols)
        {
            foreach (var loc in refGroup.Locations)
            {
                if (!loc.Location.IsInSource)
                {
                    continue;
                }

                var path = loc.Document.FilePath ?? loc.Location.SourceTree?.FilePath ?? string.Empty;
                AddSpan(path, loc.Location.SourceSpan.Start, loc.Location.SourceSpan.Length);
            }
        }

        var fileEdits = new List<FileTextEdits>(spansByFile.Count);
        foreach (var (filePath, spans) in spansByFile)
        {
            var edits = spans
                .OrderByDescending(s => s.Start)
                .Select(s => new TextEdit(s.Start, s.Length, newName))
                .ToList();
            if (edits.Count > 0)
            {
                fileEdits.Add(new FileTextEdits(filePath, edits));
            }
        }

        string? fromPath = null;
        string? toPath = null;
        if (renameFile && CanRenameFileForSymbol(symbol, document.FilePath) && !string.IsNullOrWhiteSpace(document.FilePath))
        {
            var dir = Path.GetDirectoryName(document.FilePath);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                var candidate = Path.Combine(dir, $"{newName}.cs");
                if (!File.Exists(candidate))
                {
                    fromPath = document.FilePath;
                    toPath = candidate;
                }
            }
        }

        return new RenameResult(fileEdits, fromPath, toPath);
    }

    private static bool CanRenameFileForSymbol(ISymbol symbol, string? filePath)
    {
        if (symbol is not INamedTypeSymbol typeSymbol ||
            typeSymbol.ContainingType is not null ||
            string.IsNullOrWhiteSpace(filePath) ||
            !filePath.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var fileBase = Path.GetFileNameWithoutExtension(filePath);
        return string.Equals(fileBase, typeSymbol.Name, StringComparison.Ordinal);
    }

    private static async Task<(ISymbol? Symbol, SyntaxToken? Token)> ResolveRenameableSymbolAsync(
        Document roslynDoc,
        int position,
        CancellationToken cancellationToken)
    {
        var root = await roslynDoc.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        var semanticModel = await roslynDoc.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
        if (root is null || semanticModel is null || root.Span.Length == 0)
        {
            return (null, null);
        }

        var safePos = Math.Clamp(position, 0, Math.Max(0, root.Span.End - 1));
        var token = root.FindToken(safePos);
        if (!token.IsKind(SyntaxKind.IdentifierToken) && position > 0)
        {
            var prev = root.FindToken(position - 1);
            if (prev.IsKind(SyntaxKind.IdentifierToken) && prev.Span.End >= position)
            {
                token = prev;
            }
        }

        if (!token.IsKind(SyntaxKind.IdentifierToken) || token.Parent is null)
        {
            return (null, null);
        }

        ISymbol? symbol = semanticModel.GetDeclaredSymbol(token.Parent, cancellationToken);
        if (symbol is null)
        {
            var info = semanticModel.GetSymbolInfo(token.Parent, cancellationToken);
            symbol = info.Symbol;
        }

        if (symbol is null)
        {
            return (null, null);
        }

        // Map constructor back to its declaring type so renaming a constructor renames the class.
        if (symbol is IMethodSymbol { MethodKind: MethodKind.Constructor or MethodKind.Destructor, ContainingType: { } ownerType })
        {
            symbol = ownerType;
        }

        // Only rename symbols declared in source inside our workspace (including namespaces).
        if (symbol.Kind == SymbolKind.Namespace)
        {
            return symbol.Locations.Any(l => l.IsInSource) ? (symbol, token) : (null, null);
        }

        if (symbol.Locations.All(l => !l.IsInSource) || symbol.Kind == SymbolKind.ErrorType)
        {
            return (null, null);
        }

        return (symbol, token);
    }

    private static async Task<RenameResult> RenameNamespaceAcrossSolutionAsync(
        INamespaceSymbol nsSymbol,
        string newSegmentName,
        Solution solution,
        CancellationToken cancellationToken)
    {
        var oldFullNs = nsSymbol.ToDisplayString();
        var oldLastDot = oldFullNs.LastIndexOf('.');
        var newFullNs = oldLastDot >= 0 ? $"{oldFullNs[..(oldLastDot + 1)]}{newSegmentName}" : newSegmentName;

        var editsByFile = new Dictionary<string, List<TextEdit>>(StringComparer.OrdinalIgnoreCase);
        void AddEdit(string? filePath, int start, int length, string replacement)
        {
            if (string.IsNullOrWhiteSpace(filePath) || length <= 0)
            {
                return;
            }

            if (!editsByFile.TryGetValue(filePath, out var list))
            {
                list = [];
                editsByFile[filePath] = list;
            }

            list.Add(new TextEdit(start, length, replacement));
        }

        foreach (var project in solution.Projects)
        {
            foreach (var doc in project.Documents)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (string.IsNullOrWhiteSpace(doc.FilePath))
                {
                    continue;
                }

                var root = await doc.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
                if (root is not CompilationUnitSyntax unit)
                {
                    continue;
                }

                foreach (var nsDecl in unit.Members.OfType<BaseNamespaceDeclarationSyntax>())
                {
                    var name = nsDecl.Name.ToString();
                    if (string.Equals(name, oldFullNs, StringComparison.Ordinal))
                    {
                        AddEdit(doc.FilePath, nsDecl.Name.SpanStart, nsDecl.Name.Span.Length, newFullNs);
                    }
                    else if (name.StartsWith(oldFullNs + ".", StringComparison.Ordinal))
                    {
                        AddEdit(doc.FilePath, nsDecl.Name.SpanStart, oldFullNs.Length, newFullNs);
                    }
                }

                foreach (var u in unit.Usings)
                {
                    var uName = u.Name?.ToString();
                    if (string.Equals(uName, oldFullNs, StringComparison.Ordinal))
                    {
                        AddEdit(doc.FilePath, u.Name!.SpanStart, u.Name.Span.Length, newFullNs);
                    }
                    else if (uName is not null && uName.StartsWith(oldFullNs + ".", StringComparison.Ordinal))
                    {
                        AddEdit(doc.FilePath, u.Name!.SpanStart, oldFullNs.Length, newFullNs);
                    }
                }
            }
        }

        var fileEdits = editsByFile
            .Select(kvp => new FileTextEdits(kvp.Key, kvp.Value.OrderByDescending(e => e.Start).ToList()))
            .ToList();
        return new RenameResult(fileEdits);
    }
}
