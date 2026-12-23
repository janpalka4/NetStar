using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.FindSymbols;
using NetStar.Sdk;

namespace NetStar.Plugin.CSharp;

/// <summary>
/// Reorders, renames, removes, or adds parameters on a C# method or constructor and updates all call sites
/// across the workspace (Visual Studio: <c>Ctrl+R, Ctrl+O</c> / <c>Ctrl+R, Ctrl+V</c>).
/// </summary>
public sealed class CSharpChangeSignatureProvider : IChangeSignatureProvider
{
    private readonly CSharpWorkspaceService _workspaceService;

    public CSharpChangeSignatureProvider(CSharpWorkspaceService workspaceService)
    {
        _workspaceService = workspaceService ?? throw new ArgumentNullException(nameof(workspaceService));
    }

    public async Task<SignatureInfo?> PrepareChangeSignatureAsync(
        IDocument document,
        int position,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        cancellationToken.ThrowIfCancellationRequested();

        var roslynDoc = _workspaceService.SyncDocument(document);
        var (methodSymbol, methodDecl) = await ResolveMethodAsync(roslynDoc, position, cancellationToken).ConfigureAwait(false);
        if (methodSymbol is null || methodDecl is null)
        {
            return null;
        }

        var format = SymbolDisplayFormat.MinimallyQualifiedFormat
            .WithMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.UseSpecialTypes | SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

        var parameters = methodSymbol.Parameters
            .Select((p, idx) => new ParameterSignatureInfo(
                p.Name,
                p.Type.ToDisplayString(format),
                idx,
                p.HasExplicitDefaultValue ? FormatDefault(p.ExplicitDefaultValue) : null))
            .ToList();

        var returnType = methodSymbol.MethodKind == MethodKind.Constructor
            ? string.Empty
            : methodSymbol.ReturnType.ToDisplayString(format);

        return new SignatureInfo(
            methodSymbol.MethodKind == MethodKind.Constructor ? methodSymbol.ContainingType.Name : methodSymbol.Name,
            returnType,
            parameters,
            methodSymbol.ContainingType?.Name);
    }

    public async Task<RenameResult> ApplyChangeSignatureAsync(
        IDocument document,
        int position,
        ChangeSignatureRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        var roslynDoc = _workspaceService.SyncDocument(document);
        var (methodSymbol, _) = await ResolveMethodAsync(roslynDoc, position, cancellationToken).ConfigureAwait(false);
        if (methodSymbol is null)
        {
            return new RenameResult([], ErrorMessage: "No method or constructor found at the cursor position.");
        }

        // Validate new parameter names.
        var seenNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var p in request.NewParameters)
        {
            if (!CSharpRenameProvider.IsValidCSharpIdentifier(p.Name))
            {
                return new RenameResult([], ErrorMessage: $"'{p.Name}' is not a valid parameter identifier.");
            }

            if (!seenNames.Add(p.Name))
            {
                return new RenameResult([], ErrorMessage: $"Duplicate parameter name '{p.Name}'.");
            }
        }

        var editsByFile = new Dictionary<string, List<TextEdit>>(StringComparer.OrdinalIgnoreCase);
        void AddEdit(string? path, TextEdit edit)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return;
            }

            if (!editsByFile.TryGetValue(path, out var list))
            {
                list = [];
                editsByFile[path] = list;
            }

            list.Add(edit);
        }

        // 1. Update declaration parameter list (+ rename parameter usages inside method body).
        foreach (var loc in methodSymbol.Locations)
        {
            if (!loc.IsInSource || loc.SourceTree is null)
            {
                continue;
            }

            var root = await loc.SourceTree.GetRootAsync(cancellationToken).ConfigureAwait(false);
            var declNode = root.FindNode(loc.SourceSpan).AncestorsAndSelf().OfType<BaseMethodDeclarationSyntax>().FirstOrDefault();
            if (declNode is null)
            {
                continue;
            }

            var filePath = string.IsNullOrWhiteSpace(loc.SourceTree.FilePath)
                ? document.FilePath ?? string.Empty
                : loc.SourceTree.FilePath;

            var newParamText = string.Join(", ", request.NewParameters.Select(p =>
                string.IsNullOrWhiteSpace(p.DefaultValue)
                    ? $"{p.Type} {p.Name}"
                    : $"{p.Type} {p.Name} = {p.DefaultValue}"));

            var openEnd = declNode.ParameterList.OpenParenToken.Span.End;
            var closeStart = declNode.ParameterList.CloseParenToken.SpanStart;
            AddEdit(filePath, new TextEdit(openEnd, closeStart - openEnd, newParamText));

            // Rename parameter references inside the body when OriginalIndex >= 0 and Name changed.
            var renames = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var p in request.NewParameters)
            {
                if (p.OriginalIndex >= 0 && p.OriginalIndex < methodSymbol.Parameters.Length)
                {
                    var oldName = methodSymbol.Parameters[p.OriginalIndex].Name;
                    if (!string.Equals(oldName, p.Name, StringComparison.Ordinal))
                    {
                        renames[oldName] = p.Name;
                    }
                }
            }

            if (renames.Count > 0)
            {
                var bodyNode = (SyntaxNode?)declNode.Body ?? declNode.ExpressionBody;
                if (bodyNode is not null)
                {
                    foreach (var id in bodyNode.DescendantNodes().OfType<IdentifierNameSyntax>())
                    {
                        if (renames.TryGetValue(id.Identifier.Text, out var newParamName))
                        {
                            AddEdit(filePath, new TextEdit(id.SpanStart, id.Span.Length, newParamName));
                        }
                    }
                }
            }
        }

        // 2. Update all call sites across the solution.
        var solution = _workspaceService.CurrentSolution;
        var refs = await SymbolFinder.FindReferencesAsync(methodSymbol, solution, cancellationToken).ConfigureAwait(false);
        foreach (var refGroup in refs)
        {
            foreach (var refLoc in refGroup.Locations)
            {
                if (!refLoc.Location.IsInSource || refLoc.Location.SourceTree is null)
                {
                    continue;
                }

                var root = await refLoc.Location.SourceTree.GetRootAsync(cancellationToken).ConfigureAwait(false);
                var refNode = root.FindNode(refLoc.Location.SourceSpan);
                ArgumentListSyntax? argList = refNode.AncestorsAndSelf()
                    .Select(n => n switch
                    {
                        InvocationExpressionSyntax inv => inv.ArgumentList,
                        ObjectCreationExpressionSyntax obj => obj.ArgumentList,
                        _ => null
                    })
                    .FirstOrDefault(al => al is not null);

                if (argList is null)
                {
                    continue;
                }

                var origArgs = argList.Arguments.Select(a => a.ToString()).ToList();
                var newArgs = new List<string>(request.NewParameters.Count);
                foreach (var p in request.NewParameters)
                {
                    if (p.OriginalIndex >= 0 && p.OriginalIndex < origArgs.Count)
                    {
                        newArgs.Add(origArgs[p.OriginalIndex]);
                    }
                    else if (p.OriginalIndex < 0)
                    {
                        newArgs.Add(string.IsNullOrWhiteSpace(p.DefaultValue) ? "default" : p.DefaultValue);
                    }
                }

                var path = refLoc.Document.FilePath ?? refLoc.Location.SourceTree.FilePath;
                var openEnd = argList.OpenParenToken.Span.End;
                var closeStart = argList.CloseParenToken.SpanStart;
                AddEdit(path, new TextEdit(openEnd, closeStart - openEnd, string.Join(", ", newArgs)));
            }
        }

        var fileEdits = editsByFile
            .Select(kvp => new FileTextEdits(
                kvp.Key,
                kvp.Value.Distinct().OrderByDescending(e => e.Start).ToList()))
            .ToList();

        return new RenameResult(fileEdits);
    }

    private static async Task<(IMethodSymbol? Symbol, BaseMethodDeclarationSyntax? Syntax)> ResolveMethodAsync(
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
        var decl = token.Parent?.AncestorsAndSelf().OfType<BaseMethodDeclarationSyntax>().FirstOrDefault();
        if (decl is not null && semanticModel.GetDeclaredSymbol(decl, cancellationToken) is IMethodSymbol declaredMethod)
        {
            return (declaredMethod, decl);
        }

        // Also allow invoking on a call site.
        var inv = token.Parent?.AncestorsAndSelf().OfType<InvocationExpressionSyntax>().FirstOrDefault();
        if (inv is not null && semanticModel.GetSymbolInfo(inv, cancellationToken).Symbol is IMethodSymbol calledMethod &&
            calledMethod.Locations.Any(l => l.IsInSource))
        {
            return (calledMethod, null);
        }

        return (null, null);
    }

    private static string? FormatDefault(object? value) => value switch
    {
        null => "null",
        bool b => b ? "true" : "false",
        string s => SymbolDisplay.FormatLiteral(s, quote: true),
        char c => SymbolDisplay.FormatLiteral(c, quote: true),
        _ => value.ToString()
    };
}
