using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using NetStar.Sdk;

namespace NetStar.Plugin.CSharp;

/// <summary>
/// Roslyn code action provider (Alt+Enter) pro C#.
/// Nabízí rychlé opravy a refaktoringy:
/// - doplnění chybějících <c>using</c> direktiv,
/// - převedení <c>var</c> na explicitní typ,
/// - doplnění složených závorek těla podmínky / cyklu (<c>if</c>, <c>else</c>, <c>for</c>, <c>foreach</c>, <c>while</c>),
/// - rozdělení / spojení parametrů a argumentů (Chop / Join line).
/// </summary>
public sealed class CSharpCodeActionProvider : ICodeActionProvider
{
    private readonly CSharpWorkspaceService _workspaceService;

    public CSharpCodeActionProvider(CSharpWorkspaceService workspaceService)
    {
        _workspaceService = workspaceService ?? throw new ArgumentNullException(nameof(workspaceService));
    }

    public Task<IReadOnlyList<CodeActionItem>> GetCodeActionsAsync(
        IDocument document,
        int position,
        CancellationToken cancellationToken) =>
        GetCodeActionsAsync(document, position, position, cancellationToken);

    public async Task<IReadOnlyList<CodeActionItem>> GetCodeActionsAsync(
        IDocument document,
        int selectionStart,
        int selectionEnd,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        cancellationToken.ThrowIfCancellationRequested();

        var text = document.GetText();
        var clampedStart = Math.Clamp(Math.Min(selectionStart, selectionEnd), 0, text.Length);
        var clampedEnd = Math.Clamp(Math.Max(selectionStart, selectionEnd), 0, text.Length);
        var clampedPos = clampedEnd;

        var roslynDocument = _workspaceService.SyncDocument(document);
        var root = await roslynDocument.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        var semanticModel = await roslynDocument.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
        if (root is null || semanticModel is null)
        {
            return [];
        }

        var actions = new List<CodeActionItem>();

        // 1. Add missing `using <Namespace>;` for unresolved identifier at caret (+ In File / In Project / In Solution).
        AddMissingUsingActions(root, semanticModel, document.FilePath, text, clampedPos, actions, cancellationToken);

        // 2. Fix missing or mismatched namespace (+ In File / In Project / In Solution).
        AddNamespaceFixActions(root, document.FilePath, text, actions, cancellationToken);

        // 3. Remove/Sort unused usings & block/file-scoped namespace conversions (+ In File / In Project / In Solution).
        AddUsingAndNamespaceCleanupActions(root, semanticModel, document.FilePath, text, clampedPos, actions, cancellationToken);

        // 4. Implement missing interface members (throwing NotImplementedException).
        TryAddImplementInterfaceActions(root, semanticModel, text, clampedPos, actions, cancellationToken);

        // 5. Convert `var` to explicit type.
        TryAddExplicitTypeAction(root, semanticModel, clampedPos, actions, cancellationToken);

        // 6. Add braces to single-statement condition/loop bodies (`if`, `else`, `for`, `foreach`, `while`).
        TryAddBracesAction(root, text, clampedPos, actions);

        // 7. Chop (multi-line) / Join (single-line) parameter lists, argument lists, and initializers.
        TryAddWrapOrChopActions(root, text, clampedPos, actions);

        // 8. Phase 2 context refactorings.
        CSharpRefactoringHelper.AddContextRefactorings(root, semanticModel, text, clampedStart, clampedEnd, actions, cancellationToken);

        // 9. Phase 3 code generation actions.
        CSharpCodeGenerationHelper.AddCodeGenerationActions(root, semanticModel, text, clampedPos, actions, cancellationToken);

        // 10. Phase 4 structural refactorings (Extract Method, Extract Interface, Move Type, Encapsulate Field).
        CSharpStructuralRefactoringHelper.AddStructuralRefactorings(root, semanticModel, document.FilePath, text, clampedStart, clampedEnd, actions, cancellationToken);

        // 11. Advanced actions (explicit interface impl, foreach<->for, LINQ simplify, string concat, #pragma suppress).
        CSharpAdvancedActionsHelper.AddAdvancedActions(root, semanticModel, document.FilePath, text, clampedPos, actions, cancellationToken);

        // 12. Hierarchy refactorings (Extract base class, Pull member up).
        CSharpHierarchyRefactoringHelper.AddHierarchyRefactorings(root, semanticModel, document.FilePath, text, clampedPos, actions, cancellationToken);

        // Sort: QuickFix first, then Refactoring, then Generate.
        return actions
            .OrderBy(a => a.Category)
            .ThenBy(a => a.Scope)
            .ToList();
    }

    private void AddUsingAndNamespaceCleanupActions(
        SyntaxNode root,
        SemanticModel semanticModel,
        string? filePath,
        string text,
        int clampedPos,
        List<CodeActionItem> actions,
        CancellationToken cancellationToken)
    {
        if (root is not CompilationUnitSyntax unit)
        {
            return;
        }

        // Only offer using cleanup actions when caret is inside the using directives block.
        if (unit.Usings.Count > 0 && clampedPos <= unit.Usings[^1].Span.End)
        {
            var removeEdits = CSharpUsingCleanupHelper.CreateRemoveUnusedUsingsEdits(root, semanticModel, text, cancellationToken);
            if (removeEdits.Count > 0)
            {
                actions.Add(new CodeActionItem("Remove unused usings", removeEdits, CodeActionScope.File, Category: CodeActionCategory.QuickFix));
                AddScopedFileCleanupAction("Remove unused usings", filePath, removeEdits,
                    (r, sm, t, ct) => sm is not null ? CSharpUsingCleanupHelper.CreateRemoveUnusedUsingsEdits(r, sm, t, ct) : [],
                    actions, cancellationToken);
            }

            var sortEdits = CSharpUsingCleanupHelper.CreateSortUsingsEdits(root, text);
            if (sortEdits.Count > 0)
            {
                actions.Add(new CodeActionItem("Sort usings", sortEdits, CodeActionScope.File, Category: CodeActionCategory.Refactoring));
                AddScopedFileCleanupAction("Sort usings", filePath, sortEdits,
                    (r, _, t, _) => CSharpUsingCleanupHelper.CreateSortUsingsEdits(r, t),
                    actions, cancellationToken);
            }

            var bothEdits = CSharpUsingCleanupHelper.CreateRemoveAndSortUsingsEdits(root, semanticModel, text, cancellationToken);
            if (bothEdits.Count > 0 && (removeEdits.Count > 0 || sortEdits.Count > 0))
            {
                actions.Add(new CodeActionItem("Remove and sort usings", bothEdits, CodeActionScope.File, Category: CodeActionCategory.QuickFix));
                AddScopedFileCleanupAction("Remove and sort usings", filePath, bothEdits,
                    CSharpUsingCleanupHelper.CreateRemoveAndSortUsingsEdits,
                    actions, cancellationToken);
            }
        }

        // Block <-> file-scoped namespace conversion when caret is on namespace keyword/name.
        var blockNs = unit.Members.OfType<NamespaceDeclarationSyntax>().FirstOrDefault();
        if (blockNs is not null && clampedPos >= blockNs.NamespaceKeyword.SpanStart && clampedPos <= blockNs.Name.Span.End)
        {
            var toFileEdits = CSharpUsingCleanupHelper.CreateBlockToFileScopedNamespaceEdits(root, text);
            if (toFileEdits.Count > 0)
            {
                actions.Add(new CodeActionItem("Convert to file-scoped namespace", toFileEdits, CodeActionScope.File, Category: CodeActionCategory.Refactoring));
                AddScopedFileCleanupAction("Convert to file-scoped namespace", filePath, toFileEdits,
                    (r, _, t, _) => CSharpUsingCleanupHelper.CreateBlockToFileScopedNamespaceEdits(r, t),
                    actions, cancellationToken);
            }
        }

        var fileNs = unit.Members.OfType<FileScopedNamespaceDeclarationSyntax>().FirstOrDefault();
        if (fileNs is not null && clampedPos >= fileNs.NamespaceKeyword.SpanStart && clampedPos <= fileNs.SemicolonToken.Span.End)
        {
            var toBlockEdits = CSharpUsingCleanupHelper.CreateFileToBlockScopedNamespaceEdits(root, text);
            if (toBlockEdits.Count > 0)
            {
                actions.Add(new CodeActionItem("Convert to block-scoped namespace", toBlockEdits, CodeActionScope.File, Category: CodeActionCategory.Refactoring));
                AddScopedFileCleanupAction("Convert to block-scoped namespace", filePath, toBlockEdits,
                    (r, _, t, _) => CSharpUsingCleanupHelper.CreateFileToBlockScopedNamespaceEdits(r, t),
                    actions, cancellationToken);
            }
        }
    }

    private void AddScopedFileCleanupAction(
        string title,
        string? filePath,
        IReadOnlyList<TextEdit> currentEdits,
        Func<SyntaxNode, SemanticModel?, string, CancellationToken, IReadOnlyList<TextEdit>> computeEdits,
        List<CodeActionItem> actions,
        CancellationToken cancellationToken)
    {
        var normalizedActive = NormalizePathSafe(filePath);
        var csprojPath = CSharpNamespaceHelper.FindProjectFile(filePath);
        if (csprojPath is not null)
        {
            var extra = CollectEditsForFiles(CSharpNamespaceHelper.EnumerateProjectCSharpFiles(csprojPath), normalizedActive, computeEdits, cancellationToken);
            actions.Add(new CodeActionItem(title, currentEdits, CodeActionScope.Project, extra, CodeActionCategory.Refactoring));
        }

        var solutionRoot = _workspaceService.SolutionRoot;
        if (!string.IsNullOrWhiteSpace(solutionRoot) && Directory.Exists(solutionRoot))
        {
            var extra = CollectEditsForFiles(CSharpNamespaceHelper.EnumerateSolutionCSharpFiles(solutionRoot, filePath), normalizedActive, computeEdits, cancellationToken);
            actions.Add(new CodeActionItem(title, currentEdits, CodeActionScope.Solution, extra, CodeActionCategory.Refactoring));
        }
    }

    private List<FileTextEdits> CollectEditsForFiles(
        IReadOnlyList<string> filePaths,
        string? normalizedActive,
        Func<SyntaxNode, SemanticModel?, string, CancellationToken, IReadOnlyList<TextEdit>> computeEdits,
        CancellationToken cancellationToken)
    {
        var results = new List<FileTextEdits>();
        foreach (var path in filePaths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (CSharpNamespaceHelper.IsExcludedPath(path) ||
                (normalizedActive is not null && string.Equals(NormalizePathSafe(path), normalizedActive, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            string fileText;
            try
            {
                fileText = File.ReadAllText(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            var roslynDoc = _workspaceService.GetDocumentByPath(path);
            SyntaxNode? r = null;
            SemanticModel? sm = null;
            if (roslynDoc is not null)
            {
                r = roslynDoc.GetSyntaxRootAsync(cancellationToken).GetAwaiter().GetResult();
                sm = roslynDoc.GetSemanticModelAsync(cancellationToken).GetAwaiter().GetResult();
            }
            else
            {
                r = CSharpSyntaxTree.ParseText(
                    fileText,
                    CSharpWorkspaceService.CreateParseOptions(_workspaceService.IsStandaloneFileBasedProgram(path)),
                    cancellationToken: cancellationToken).GetRoot(cancellationToken);
            }

            if (r is null)
            {
                continue;
            }

            var edits = computeEdits(r, sm, fileText, cancellationToken);
            if (edits.Count > 0)
            {
                results.Add(new FileTextEdits(path, edits));
            }
        }

        return results;
    }

    private void AddMissingUsingActions(
        SyntaxNode root,
        SemanticModel semanticModel,
        string? filePath,
        string text,
        int clampedPos,
        List<CodeActionItem> actions,
        CancellationToken cancellationToken)
    {
        var token = FindIdentifierTokenAt(root, clampedPos);
        if (token is null)
        {
            return;
        }

        var identifierName = token.Value.Text;
        if (string.IsNullOrWhiteSpace(identifierName))
        {
            return;
        }

        // Pokud symbol už existuje a je správně vyřešený, using netřeba nabízet.
        if (token.Value.Parent is SimpleNameSyntax simpleName)
        {
            var info = semanticModel.GetSymbolInfo(simpleName, cancellationToken);
            if (info.Symbol is not null && info.Symbol.Kind is not SymbolKind.ErrorType)
            {
                return;
            }
        }

        var existingUsings = GetExistingUsingNamespaces(root);
        var matchingNamespaces = FindNamespacesContainingType(semanticModel.Compilation, identifierName, cancellationToken)
            .Where(ns => !existingUsings.Contains(ns))
            .OrderBy(ns => ns, StringComparer.Ordinal)
            .ToList();

        if (matchingNamespaces.Count == 0)
        {
            return;
        }

        var insertOffset = FindUsingInsertOffset(root, text);
        foreach (var ns in matchingNamespaces)
        {
            var editText = BuildUsingInsertText(text, insertOffset, ns);
            actions.Add(new CodeActionItem($"using {ns};", [new TextEdit(insertOffset, 0, editText)]));
        }

        // Fix-all scopes: In File, In Project, In Solution.
        var typeNamespaceIndex = BuildTypeNamespaceIndex(semanticModel.Compilation, cancellationToken);
        var fileEdits = CreateMissingUsingEditsForDocument(root, semanticModel, text, typeNamespaceIndex, cancellationToken);
        if (fileEdits.Count > 0)
        {
            actions.Add(new CodeActionItem(
                "Add missing usings",
                fileEdits,
                CodeActionScope.File));
        }

        var csprojPath = CSharpNamespaceHelper.FindProjectFile(filePath);
        if (csprojPath is not null)
        {
            var projectFiles = CSharpNamespaceHelper.EnumerateProjectCSharpFiles(csprojPath);
            var additionalProjectEdits = CollectMissingUsingEditsForFiles(
                projectFiles,
                filePath,
                semanticModel.Compilation,
                typeNamespaceIndex,
                cancellationToken);
            if (fileEdits.Count > 0 || additionalProjectEdits.Count > 0)
            {
                actions.Add(new CodeActionItem(
                    "Add missing usings",
                    fileEdits,
                    CodeActionScope.Project,
                    additionalProjectEdits));
            }
        }

        var solutionRoot = _workspaceService.SolutionRoot;
        if (!string.IsNullOrWhiteSpace(solutionRoot) && Directory.Exists(solutionRoot))
        {
            var solutionFiles = CSharpNamespaceHelper.EnumerateSolutionCSharpFiles(solutionRoot, filePath);
            var additionalSolutionEdits = CollectMissingUsingEditsForFiles(
                solutionFiles,
                filePath,
                semanticModel.Compilation,
                typeNamespaceIndex,
                cancellationToken);
            if (fileEdits.Count > 0 || additionalSolutionEdits.Count > 0)
            {
                actions.Add(new CodeActionItem(
                    "Add missing usings",
                    fileEdits,
                    CodeActionScope.Solution,
                    additionalSolutionEdits));
            }
        }
    }

    private void AddNamespaceFixActions(
        SyntaxNode root,
        string? filePath,
        string text,
        List<CodeActionItem> actions,
        CancellationToken cancellationToken)
    {
        var expectedNs = CSharpNamespaceHelper.ComputeExpectedNamespace(filePath);
        if (string.IsNullOrWhiteSpace(expectedNs))
        {
            return;
        }

        var currentEdits = CSharpNamespaceHelper.CreateNamespaceEdits(root, text, expectedNs);
        if (currentEdits.Count == 0)
        {
            return;
        }

        actions.Add(new CodeActionItem(
            $"Fix namespace to '{expectedNs}'",
            currentEdits,
            CodeActionScope.File));

        var csprojPath = CSharpNamespaceHelper.FindProjectFile(filePath);
        if (csprojPath is not null)
        {
            var projectFiles = CSharpNamespaceHelper.EnumerateProjectCSharpFiles(csprojPath);
            var additionalProjectEdits = CollectNamespaceEditsForFiles(projectFiles, filePath, cancellationToken);
            actions.Add(new CodeActionItem(
                "Fix namespaces",
                currentEdits,
                CodeActionScope.Project,
                additionalProjectEdits));
        }

        var solutionRoot = _workspaceService.SolutionRoot;
        if (!string.IsNullOrWhiteSpace(solutionRoot) && Directory.Exists(solutionRoot))
        {
            var solutionFiles = CSharpNamespaceHelper.EnumerateSolutionCSharpFiles(solutionRoot, filePath);
            var additionalSolutionEdits = CollectNamespaceEditsForFiles(solutionFiles, filePath, cancellationToken);
            actions.Add(new CodeActionItem(
                "Fix namespaces",
                currentEdits,
                CodeActionScope.Solution,
                additionalSolutionEdits));
        }
    }

    private static List<FileTextEdits> CollectNamespaceEditsForFiles(
        IReadOnlyList<string> filePaths,
        string? activeFilePath,
        CancellationToken cancellationToken)
    {
        var results = new List<FileTextEdits>();
        var normalizedActive = NormalizePathSafe(activeFilePath);

        foreach (var path in filePaths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (CSharpNamespaceHelper.IsExcludedPath(path))
            {
                continue;
            }

            if (normalizedActive is not null &&
                string.Equals(NormalizePathSafe(path), normalizedActive, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var expectedNs = CSharpNamespaceHelper.ComputeExpectedNamespace(path);
            if (string.IsNullOrWhiteSpace(expectedNs))
            {
                continue;
            }

            string fileText;
            try
            {
                fileText = File.ReadAllText(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            var tree = CSharpSyntaxTree.ParseText(fileText, cancellationToken: cancellationToken);
            var fileRoot = tree.GetRoot(cancellationToken);
            var edits = CSharpNamespaceHelper.CreateNamespaceEdits(fileRoot, fileText, expectedNs);
            if (edits.Count > 0)
            {
                results.Add(new FileTextEdits(path, edits));
            }
        }

        return results;
    }

    private List<FileTextEdits> CollectMissingUsingEditsForFiles(
        IReadOnlyList<string> filePaths,
        string? activeFilePath,
        Compilation compilation,
        Dictionary<string, List<string>> typeNamespaceIndex,
        CancellationToken cancellationToken)
    {
        var results = new List<FileTextEdits>();
        var normalizedActive = NormalizePathSafe(activeFilePath);

        foreach (var path in filePaths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (CSharpNamespaceHelper.IsExcludedPath(path))
            {
                continue;
            }

            if (normalizedActive is not null &&
                string.Equals(NormalizePathSafe(path), normalizedActive, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var roslynDoc = _workspaceService.GetDocumentByPath(path);
            SyntaxNode? fileRoot = null;
            SemanticModel? fileModel = null;
            string fileText;

            try
            {
                fileText = File.ReadAllText(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            if (roslynDoc is not null)
            {
                fileRoot = roslynDoc.GetSyntaxRootAsync(cancellationToken).GetAwaiter().GetResult();
                fileModel = roslynDoc.GetSemanticModelAsync(cancellationToken).GetAwaiter().GetResult();
            }

            if (fileRoot is null || fileModel is null)
            {
                continue;
            }

            var edits = CreateMissingUsingEditsForDocument(fileRoot, fileModel, fileText, typeNamespaceIndex, cancellationToken);
            if (edits.Count > 0)
            {
                results.Add(new FileTextEdits(path, edits));
            }
        }

        return results;
    }

    private static IReadOnlyList<TextEdit> CreateMissingUsingEditsForDocument(
        SyntaxNode root,
        SemanticModel semanticModel,
        string text,
        Dictionary<string, List<string>> typeNamespaceIndex,
        CancellationToken cancellationToken)
    {
        var existingUsings = GetExistingUsingNamespaces(root);
        var namespacesToAdd = new SortedSet<string>(StringComparer.Ordinal);

        foreach (var node in root.DescendantNodes())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (node is not IdentifierNameSyntax idName)
            {
                continue;
            }

            // Skip declarations and qualified right-hand sides (`Foo.Bar`).
            if (idName.Parent is QualifiedNameSyntax qn && qn.Right == idName)
            {
                continue;
            }

            if (idName.Parent is MemberAccessExpressionSyntax ma && ma.Name == idName)
            {
                continue;
            }

            if (idName.Parent is UsingDirectiveSyntax or NamespaceDeclarationSyntax or FileScopedNamespaceDeclarationSyntax)
            {
                continue;
            }

            var info = semanticModel.GetSymbolInfo(idName, cancellationToken);
            if (info.Symbol is not null && info.Symbol.Kind is not SymbolKind.ErrorType)
            {
                continue;
            }

            if (typeNamespaceIndex.TryGetValue(idName.Identifier.Text, out var candidates))
            {
                var missing = candidates.Where(ns => !existingUsings.Contains(ns)).ToList();
                // Auto-add only when unambiguous (single matching namespace).
                if (missing.Count == 1)
                {
                    namespacesToAdd.Add(missing[0]);
                }
            }
        }

        if (namespacesToAdd.Count == 0)
        {
            return [];
        }

        var insertOffset = FindUsingInsertOffset(root, text);
        var lineEnding = GetLineEnding(text);
        var block = insertOffset == 0
            ? string.Concat(namespacesToAdd.Select(ns => $"using {ns};{lineEnding}"))
            : string.Concat(namespacesToAdd.Select(ns => $"{lineEnding}using {ns};"));

        return [new TextEdit(insertOffset, 0, block)];
    }

    private static Dictionary<string, List<string>> BuildTypeNamespaceIndex(
        Compilation compilation,
        CancellationToken cancellationToken)
    {
        var index = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var seen = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var stack = new Stack<INamespaceSymbol>();
        stack.Push(compilation.GlobalNamespace);

        while (stack.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var ns = stack.Pop();
            if (!ns.IsGlobalNamespace)
            {
                string? nsName = null;
                foreach (var type in ns.GetTypeMembers())
                {
                    if (type.DeclaredAccessibility is not (Accessibility.Public or Accessibility.Internal))
                    {
                        continue;
                    }

                    nsName ??= ns.ToDisplayString();
                    if (!seen.TryGetValue(type.Name, out var nsSet))
                    {
                        nsSet = new HashSet<string>(StringComparer.Ordinal);
                        seen[type.Name] = nsSet;
                        index[type.Name] = [];
                    }

                    if (nsSet.Add(nsName))
                    {
                        index[type.Name].Add(nsName);
                    }
                }
            }

            foreach (var childNs in ns.GetNamespaceMembers())
            {
                stack.Push(childNs);
            }
        }

        return index;
    }

    private static string? NormalizePathSafe(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        try
        {
            return Path.GetFullPath(path);
        }
        catch
        {
            return path;
        }
    }

    private static void TryAddImplementInterfaceActions(
        SyntaxNode root,
        SemanticModel semanticModel,
        string text,
        int position,
        List<CodeActionItem> actions,
        CancellationToken cancellationToken)
    {
        if (root.Span.Length == 0)
        {
            return;
        }

        var safePos = Math.Min(position, Math.Max(0, root.Span.End - 1));
        var token = root.FindToken(safePos);
        var typeDecl = token.Parent?.AncestorsAndSelf().OfType<TypeDeclarationSyntax>().FirstOrDefault();
        if (typeDecl is null || typeDecl.BaseList is null || typeDecl.BaseList.Types.Count == 0)
        {
            return;
        }

        // Only offer when caret is on the type declaration header (identifier or base list),
        // not deep inside an unrelated method body.
        var headerStart = typeDecl.Identifier.Span.Start;
        var headerEnd = typeDecl.BaseList.Span.End;
        if (position < headerStart || position > headerEnd)
        {
            return;
        }

        if (semanticModel.GetDeclaredSymbol(typeDecl, cancellationToken) is not INamedTypeSymbol classSymbol ||
            classSymbol.TypeKind is not (TypeKind.Class or TypeKind.Struct))
        {
            return;
        }

        // If caret is on a specific base type in the base list, check it first.
        INamedTypeSymbol? focusedInterface = null;
        var baseTypeSyntax = token.Parent?.AncestorsAndSelf().OfType<BaseTypeSyntax>().FirstOrDefault();
        if (baseTypeSyntax is not null &&
            semanticModel.GetTypeInfo(baseTypeSyntax.Type, cancellationToken).Type is INamedTypeSymbol { TypeKind: TypeKind.Interface } iface)
        {
            focusedInterface = iface;
        }

        var interfacesToCheck = new List<INamedTypeSymbol>();
        if (focusedInterface is not null)
        {
            interfacesToCheck.Add(focusedInterface);
        }

        foreach (var ifaceSymbol in classSymbol.AllInterfaces)
        {
            if (!interfacesToCheck.Any(existing => SymbolEqualityComparer.Default.Equals(existing, ifaceSymbol)))
            {
                interfacesToCheck.Add(ifaceSymbol);
            }
        }

        if (interfacesToCheck.Count == 0)
        {
            return;
        }

        var insertPos = typeDecl.CloseBraceToken.SpanStart;
        var lineEnding = GetLineEnding(text);
        var classIndent = GetLineIndentation(text, typeDecl.SpanStart);
        var memberIndent = classIndent + "    ";
        var bodyIndent = memberIndent + "    ";
        var exceptionName = ResolveNotImplementedExceptionName(semanticModel, insertPos);
        var hasExistingMembers = typeDecl.Members.Count > 0;
        var openBraceEnd = typeDecl.OpenBraceToken.Span.End;
        var isSingleLineBraces = !text.Substring(openBraceEnd, Math.Max(0, insertPos - openBraceEnd)).Contains('\n');

        foreach (var ifaceSymbol in interfacesToCheck)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var unimplemented = GetUnimplementedInterfaceMembers(classSymbol, ifaceSymbol);
            if (unimplemented.Count == 0)
            {
                continue;
            }

            var memberStubs = new List<string>(unimplemented.Count);
            foreach (var member in unimplemented)
            {
                var stub = BuildInterfaceMemberStub(
                    member,
                    semanticModel,
                    insertPos,
                    memberIndent,
                    bodyIndent,
                    lineEnding,
                    exceptionName);
                if (!string.IsNullOrEmpty(stub))
                {
                    memberStubs.Add(stub);
                }
            }

            if (memberStubs.Count == 0)
            {
                continue;
            }

            var joinedStubs = string.Join($"{lineEnding}{lineEnding}", memberStubs);
            TextEdit edit;
            if (isSingleLineBraces && !hasExistingMembers)
            {
                var replacement = $"{lineEnding}{joinedStubs}{lineEnding}{classIndent}";
                edit = new TextEdit(openBraceEnd, insertPos - openBraceEnd, replacement);
            }
            else
            {
                var prefix = hasExistingMembers ? $"{lineEnding}" : string.Empty;
                var replacement = $"{prefix}{joinedStubs}{lineEnding}{classIndent}";
                var editStart = insertPos;
                while (editStart > openBraceEnd && (text[editStart - 1] == ' ' || text[editStart - 1] == '\t'))
                {
                    editStart--;
                }

                edit = new TextEdit(editStart, insertPos - editStart, replacement);
            }

            var displayName = ifaceSymbol.ToMinimalDisplayString(semanticModel, headerStart, SymbolDisplayFormat.MinimallyQualifiedFormat);
            actions.Add(new CodeActionItem(
                $"Implement interface '{displayName}'",
                [edit]));
        }
    }

    private static List<ISymbol> GetUnimplementedInterfaceMembers(
        INamedTypeSymbol classSymbol,
        INamedTypeSymbol interfaceSymbol)
    {
        var missing = new List<ISymbol>();

        // Collect members from the interface itself and any inherited interfaces that aren't implemented.
        var allInterfaces = new List<INamedTypeSymbol> { interfaceSymbol };
        foreach (var inherited in interfaceSymbol.AllInterfaces)
        {
            if (!allInterfaces.Any(i => SymbolEqualityComparer.Default.Equals(i, inherited)))
            {
                allInterfaces.Add(inherited);
            }
        }

        var seen = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
        foreach (var iface in allInterfaces)
        {
            foreach (var member in iface.GetMembers())
            {
                if (member.IsStatic || !member.IsAbstract)
                {
                    continue;
                }

                if (member is IMethodSymbol method &&
                    method.MethodKind is not (MethodKind.Ordinary))
                {
                    continue;
                }

                if (member is not (IMethodSymbol or IPropertySymbol or IEventSymbol))
                {
                    continue;
                }

                var impl = classSymbol.FindImplementationForInterfaceMember(member);
                if (impl is null && seen.Add(member))
                {
                    missing.Add(member);
                }
            }
        }

        return missing;
    }

    private static string ResolveNotImplementedExceptionName(SemanticModel semanticModel, int position)
    {
        var symbols = semanticModel.LookupNamespacesAndTypes(position, name: "NotImplementedException");
        foreach (var sym in symbols)
        {
            if (sym is INamedTypeSymbol type &&
                string.Equals(type.ContainingNamespace?.ToDisplayString(), "System", StringComparison.Ordinal))
            {
                return "NotImplementedException";
            }
        }

        return "System.NotImplementedException";
    }

    private static string BuildInterfaceMemberStub(
        ISymbol member,
        SemanticModel semanticModel,
        int position,
        string memberIndent,
        string bodyIndent,
        string lineEnding,
        string exceptionName)
    {
        var format = SymbolDisplayFormat.MinimallyQualifiedFormat
            .WithMiscellaneousOptions(
                SymbolDisplayMiscellaneousOptions.UseSpecialTypes |
                SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

        switch (member)
        {
            case IMethodSymbol method:
            {
                var returnType = method.ReturnType.ToMinimalDisplayString(semanticModel, position, format);
                var typeParams = method.TypeParameters.Length > 0
                    ? $"<{string.Join(", ", method.TypeParameters.Select(tp => tp.Name))}>"
                    : string.Empty;
                var parameters = FormatParameters(method.Parameters, semanticModel, position, format);

                return $"{memberIndent}public {returnType} {method.Name}{typeParams}({parameters}){lineEnding}" +
                       $"{memberIndent}{{{lineEnding}" +
                       $"{bodyIndent}throw new {exceptionName}();{lineEnding}" +
                       $"{memberIndent}}}";
            }
            case IPropertySymbol prop:
            {
                var propType = prop.Type.ToMinimalDisplayString(semanticModel, position, format);
                var header = prop.IsIndexer
                    ? $"{memberIndent}public {propType} this[{FormatParameters(prop.Parameters, semanticModel, position, format)}]"
                    : $"{memberIndent}public {propType} {prop.Name}";

                var accessors = new List<string>();
                if (prop.GetMethod is not null)
                {
                    accessors.Add($"{bodyIndent}get => throw new {exceptionName}();");
                }

                if (prop.SetMethod is not null)
                {
                    var setterKeyword = prop.SetMethod.IsInitOnly ? "init" : "set";
                    accessors.Add($"{bodyIndent}{setterKeyword} => throw new {exceptionName}();");
                }

                return $"{header}{lineEnding}{memberIndent}{{{lineEnding}{string.Join(lineEnding, accessors)}{lineEnding}{memberIndent}}}";
            }
            case IEventSymbol evt:
            {
                var evtType = evt.Type.ToMinimalDisplayString(semanticModel, position, format);
                return $"{memberIndent}public event {evtType} {evt.Name}{lineEnding}" +
                       $"{memberIndent}{{{lineEnding}" +
                       $"{bodyIndent}add => throw new {exceptionName}();{lineEnding}" +
                       $"{bodyIndent}remove => throw new {exceptionName}();{lineEnding}" +
                       $"{memberIndent}}}";
            }
            default:
                return string.Empty;
        }
    }

    private static string FormatParameters(
        System.Collections.Immutable.ImmutableArray<IParameterSymbol> parameters,
        SemanticModel semanticModel,
        int position,
        SymbolDisplayFormat format)
    {
        if (parameters.Length == 0)
        {
            return string.Empty;
        }

        var parts = new List<string>(parameters.Length);
        foreach (var p in parameters)
        {
            var modifier = p.RefKind switch
            {
                RefKind.Ref => "ref ",
                RefKind.Out => "out ",
                RefKind.In => "in ",
                RefKind.RefReadOnlyParameter => "ref readonly ",
                _ => p.IsParams ? "params " : string.Empty
            };

            var typeName = p.Type.ToMinimalDisplayString(semanticModel, position, format);
            var part = $"{modifier}{typeName} {p.Name}";
            if (p.HasExplicitDefaultValue)
            {
                part += $" = {FormatDefaultValue(p.ExplicitDefaultValue, p.Type)}";
            }

            parts.Add(part);
        }

        return string.Join(", ", parts);
    }

    private static string FormatDefaultValue(object? value, ITypeSymbol type)
    {
        if (value is null)
        {
            return type.IsValueType && type.OriginalDefinition.SpecialType != SpecialType.System_Nullable_T
                ? "default"
                : "null";
        }

        return value switch
        {
            bool b => b ? "true" : "false",
            string s => SymbolDisplay.FormatLiteral(s, quote: true),
            char c => SymbolDisplay.FormatLiteral(c, quote: true),
            float f => $"{f}f",
            double d => $"{d}d",
            decimal m => $"{m}m",
            _ => value.ToString() ?? "default"
        };
    }

    private static void TryAddExplicitTypeAction(
        SyntaxNode root,
        SemanticModel semanticModel,
        int position,
        List<CodeActionItem> actions,
        CancellationToken cancellationToken)
    {
        var token = root.FindToken(Math.Min(position, Math.Max(0, root.Span.End - 1)));
        var declaration = token.Parent?.AncestorsAndSelf().OfType<VariableDeclarationSyntax>().FirstOrDefault();
        if (declaration is null && position > 0)
        {
            var prevToken = root.FindToken(position - 1);
            declaration = prevToken.Parent?.AncestorsAndSelf().OfType<VariableDeclarationSyntax>().FirstOrDefault();
        }

        if (declaration is null || !declaration.Type.IsVar)
        {
            return;
        }

        // Only offer when caret is on `var` or on the variable declaration line (name / type).
        var varSpan = declaration.Type.Span;
        var declStart = varSpan.Start;
        var declEnd = declaration.Variables.Count > 0 ? declaration.Variables[0].Identifier.Span.End : varSpan.End;
        if (position < declStart || position > declEnd)
        {
            return;
        }

        var typeInfo = semanticModel.GetTypeInfo(declaration.Type, cancellationToken);
        var typeSymbol = typeInfo.Type;
        if (typeSymbol is null ||
            typeSymbol.TypeKind == TypeKind.Error ||
            typeSymbol.IsAnonymousType ||
            typeSymbol.Kind == SymbolKind.TypeParameter && string.IsNullOrEmpty(typeSymbol.Name))
        {
            return;
        }

        // For non-null initializers (e.g. `var items = new List<int>();`), avoid emitting a redundant `?`.
        if (typeSymbol.IsReferenceType &&
            typeSymbol.NullableAnnotation == NullableAnnotation.Annotated &&
            declaration.Variables.Count == 1 &&
            declaration.Variables[0].Initializer?.Value is BaseObjectCreationExpressionSyntax or ArrayCreationExpressionSyntax or ImplicitArrayCreationExpressionSyntax or CollectionExpressionSyntax)
        {
            typeSymbol = typeSymbol.WithNullableAnnotation(NullableAnnotation.NotAnnotated);
        }

        var display = typeSymbol.ToMinimalDisplayString(semanticModel, varSpan.Start, SymbolDisplayFormat.MinimallyQualifiedFormat);
        if (string.IsNullOrWhiteSpace(display) || string.Equals(display, "var", StringComparison.Ordinal))
        {
            return;
        }

        actions.Add(new CodeActionItem(
            $"Use explicit type '{display}'",
            [new TextEdit(varSpan.Start, varSpan.Length, display)]));
    }

    private static void TryAddBracesAction(
        SyntaxNode root,
        string text,
        int position,
        List<CodeActionItem> actions)
    {
        var safePos = Math.Min(position, Math.Max(0, root.Span.End - 1));
        var token = root.FindToken(safePos);
        var node = token.Parent;
        if (node is null)
        {
            return;
        }

        var lineEnding = GetLineEnding(text);
        var statementOwner = node.AncestorsAndSelf().FirstOrDefault(n =>
            n is IfStatementSyntax or ElseClauseSyntax or ForStatementSyntax or ForEachStatementSyntax or WhileStatementSyntax);

        if (statementOwner is null)
        {
            return;
        }

        StatementSyntax? body = statementOwner switch
        {
            IfStatementSyntax ifStmt => ifStmt.Statement,
            ElseClauseSyntax elseClause => elseClause.Statement,
            ForStatementSyntax forStmt => forStmt.Statement,
            ForEachStatementSyntax foreachStmt => foreachStmt.Statement,
            WhileStatementSyntax whileStmt => whileStmt.Statement,
            _ => null
        };

        // Do not suggest wrapping `else if (...)` into `else { if (...) }`.
        if (statementOwner is ElseClauseSyntax && body is IfStatementSyntax)
        {
            return;
        }

        if (body is null || body is BlockSyntax)
        {
            return;
        }

        var label = statementOwner switch
        {
            IfStatementSyntax => "if",
            ElseClauseSyntax => "else",
            ForStatementSyntax => "for",
            ForEachStatementSyntax => "foreach",
            WhileStatementSyntax => "while",
            _ => "statement"
        };

        var headerIndent = GetLineIndentation(text, statementOwner.SpanStart);
        var innerIndent = headerIndent + "    ";

        if (body is EmptyStatementSyntax)
        {
            var replacement = $"{lineEnding}{headerIndent}{{{lineEnding}{innerIndent}{lineEnding}{headerIndent}}}";
            var replaceStart = body.SpanStart;
            actions.Add(new CodeActionItem(
                $"Add braces to '{label}'",
                [new TextEdit(replaceStart, body.Span.Length, replacement)]));
            return;
        }

        var headerClosePos = statementOwner switch
        {
            IfStatementSyntax ifStmt => ifStmt.CloseParenToken.Span.End,
            ElseClauseSyntax elseClause => elseClause.ElseKeyword.Span.End,
            ForStatementSyntax forStmt => forStmt.CloseParenToken.Span.End,
            ForEachStatementSyntax foreachStmt => foreachStmt.CloseParenToken.Span.End,
            WhileStatementSyntax whileStmt => whileStmt.CloseParenToken.Span.End,
            _ => statementOwner.SpanStart
        };

        var bodyText = text.Substring(body.SpanStart, body.Span.Length).Trim();
        var wrapped = $"{lineEnding}{headerIndent}{{{lineEnding}{innerIndent}{bodyText}{lineEnding}{headerIndent}}}";
        var editLength = body.Span.End - headerClosePos;
        actions.Add(new CodeActionItem(
            $"Add braces to '{label}'",
            [new TextEdit(headerClosePos, editLength, wrapped)]));
    }

    private static void TryAddWrapOrChopActions(
        SyntaxNode root,
        string text,
        int position,
        List<CodeActionItem> actions)
    {
        var safePos = Math.Min(position, Math.Max(0, root.Span.End - 1));
        var token = root.FindToken(safePos);
        var node = token.Parent;
        if (node is null)
        {
            return;
        }

        SyntaxNode? listNode = node.AncestorsAndSelf().FirstOrDefault(n =>
            n is ParameterListSyntax { Parameters.Count: >= 2 } or
                 ArgumentListSyntax { Arguments.Count: >= 2 } or
                 InitializerExpressionSyntax { Expressions.Count: >= 2 });

        if (listNode is null)
        {
            return;
        }

        var (openEnd, closeStart, items, isBraced) = listNode switch
        {
            ParameterListSyntax pl => (
                pl.OpenParenToken.Span.End,
                pl.CloseParenToken.SpanStart,
                pl.Parameters.Select(p => text.Substring(p.SpanStart, p.Span.Length).Trim()).ToList(),
                false),
            ArgumentListSyntax al => (
                al.OpenParenToken.Span.End,
                al.CloseParenToken.SpanStart,
                al.Arguments.Select(a => text.Substring(a.SpanStart, a.Span.Length).Trim()).ToList(),
                false),
            InitializerExpressionSyntax ie => (
                ie.OpenBraceToken.Span.End,
                ie.CloseBraceToken.SpanStart,
                ie.Expressions.Select(e => text.Substring(e.SpanStart, e.Span.Length).Trim()).ToList(),
                true),
            _ => (0, 0, [], false)
        };

        if (items.Count < 2 || closeStart < openEnd)
        {
            return;
        }

        var spanLength = closeStart - openEnd;
        var currentInner = text.Substring(openEnd, spanLength);
        var isMultiline = currentInner.Contains('\n');
        var lineEnding = GetLineEnding(text);
        var baseIndent = GetLineIndentation(text, listNode.SpanStart);
        var itemIndent = baseIndent + "    ";

        if (!isMultiline)
        {
            var sep = $",{lineEnding}{itemIndent}";
            var chopped = $"{lineEnding}{itemIndent}{string.Join(sep, items)}{lineEnding}{baseIndent}";
            actions.Add(new CodeActionItem("Chop line (multi-line)", [new TextEdit(openEnd, spanLength, chopped)]));
        }
        else
        {
            var joined = isBraced
                ? $" {string.Join(", ", items)} "
                : string.Join(", ", items);
            actions.Add(new CodeActionItem("Wrap line (single-line)", [new TextEdit(openEnd, spanLength, joined)]));
        }
    }

    private static string GetLineEnding(string text) =>
        text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";

    private static string GetLineIndentation(string text, int offset)
    {
        var lineStart = offset;
        while (lineStart > 0 && text[lineStart - 1] != '\n')
        {
            lineStart--;
        }

        var i = lineStart;
        while (i < text.Length && (text[i] == ' ' || text[i] == '\t'))
        {
            i++;
        }

        return text.Substring(lineStart, i - lineStart);
    }

    public static IReadOnlyList<string> FindNamespacesContainingType(
        Compilation compilation,
        string typeName,
        CancellationToken cancellationToken)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        var stack = new Stack<INamespaceSymbol>();
        stack.Push(compilation.GlobalNamespace);

        while (stack.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var ns = stack.Pop();

            if (!ns.IsGlobalNamespace)
            {
                foreach (var type in ns.GetTypeMembers(typeName))
                {
                    if (type.DeclaredAccessibility is Accessibility.Public or Accessibility.Internal)
                    {
                        result.Add(ns.ToDisplayString());
                        break;
                    }
                }
            }

            foreach (var childNs in ns.GetNamespaceMembers())
            {
                stack.Push(childNs);
            }
        }

        return result.ToList();
    }

    public static IEnumerable<(string TypeName, string Namespace, INamedTypeSymbol Symbol)> EnumerateTypesByPrefix(
        Compilation compilation,
        string prefix,
        CancellationToken cancellationToken)
    {
        var stack = new Stack<INamespaceSymbol>();
        stack.Push(compilation.GlobalNamespace);

        while (stack.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var ns = stack.Pop();

            if (!ns.IsGlobalNamespace)
            {
                string? nsName = null;
                foreach (var type in ns.GetTypeMembers())
                {
                    if (type.DeclaredAccessibility is not (Accessibility.Public or Accessibility.Internal))
                    {
                        continue;
                    }

                    if (!type.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    nsName ??= ns.ToDisplayString();
                    yield return (type.Name, nsName, type);
                }
            }

            foreach (var childNs in ns.GetNamespaceMembers())
            {
                stack.Push(childNs);
            }
        }
    }

    public static HashSet<string> GetExistingUsingNamespaces(SyntaxNode root)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        if (root is CompilationUnitSyntax unit)
        {
            foreach (var u in unit.Usings)
            {
                if (u.Name is not null && u.Alias is null && u.StaticKeyword.IsKind(SyntaxKind.None))
                {
                    set.Add(u.Name.ToString());
                }
            }
        }

        return set;
    }

    public static int FindUsingInsertOffset(SyntaxNode root, string text)
    {
        if (root is CompilationUnitSyntax unit && unit.Usings.Count > 0)
        {
            var lastUsing = unit.Usings[^1];
            return Math.Min(lastUsing.Span.End, text.Length);
        }

        return 0;
    }

    public static string BuildUsingInsertText(string text, int insertOffset, string ns)
    {
        var lineEnding = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        if (insertOffset == 0)
        {
            return $"using {ns};{lineEnding}";
        }

        return $"{lineEnding}using {ns};";
    }

    private static SyntaxToken? FindIdentifierTokenAt(SyntaxNode root, int position)
    {
        var token = root.FindToken(Math.Min(position, Math.Max(0, root.Span.End - 1)));
        if (token.IsKind(SyntaxKind.IdentifierToken) && token.Span.Start <= position && position <= token.Span.End)
        {
            return token;
        }

        if (position > 0)
        {
            var prev = root.FindToken(position - 1);
            if (prev.IsKind(SyntaxKind.IdentifierToken) && prev.Span.Start <= position && position <= prev.Span.End)
            {
                return prev;
            }
        }

        return null;
    }
}
