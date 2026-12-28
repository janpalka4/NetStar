using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using NetStar.Sdk;

namespace NetStar.Plugin.CSharp;

/// <summary>
/// Profile-based code cleanup provider (Visual Studio: <c>Ctrl+K, Ctrl+E</c>).
/// Runs configured passes across <see cref="CodeActionScope.File"/>, <see cref="CodeActionScope.Project"/>,
/// or <see cref="CodeActionScope.Solution"/>:
/// 1. Remove &amp; sort <c>using</c> directives.
/// 2. Fix missing / mismatched namespace (<c>NS0001</c>).
/// 3. Convert block-scoped namespace to file-scoped namespace.
/// 4. Format document (<see cref="CSharpDocumentFormatter"/>).
/// </summary>
public sealed class CSharpCodeCleanupProvider : ICodeCleanupProvider
{
    private readonly CSharpWorkspaceService _workspaceService;

    public CSharpCodeCleanupProvider(CSharpWorkspaceService workspaceService)
    {
        _workspaceService = workspaceService ?? throw new ArgumentNullException(nameof(workspaceService));
    }

    public Task<IReadOnlyList<FileTextEdits>> CleanupAsync(
        IDocument document,
        CodeActionScope scope,
        FormattingOptions formattingOptions,
        CancellationToken cancellationToken) =>
        CleanupAsync(document, scope, formattingOptions, new CodeCleanupProfile(), cancellationToken);

    public async Task<IReadOnlyList<FileTextEdits>> CleanupAsync(
        IDocument document,
        CodeActionScope scope,
        FormattingOptions formattingOptions,
        CodeCleanupProfile profile,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        cancellationToken.ThrowIfCancellationRequested();

        var targets = new List<(string FilePath, string OriginalText, bool IsActive)>();
        if (scope == CodeActionScope.File || string.IsNullOrWhiteSpace(document.FilePath) || !Path.IsPathRooted(document.FilePath))
        {
            targets.Add((document.FilePath ?? string.Empty, document.GetText(), true));
        }
        else if (scope == CodeActionScope.Project)
        {
            var csproj = CSharpNamespaceHelper.FindProjectFile(document.FilePath);
            var files = csproj is not null
                ? CSharpNamespaceHelper.EnumerateProjectCSharpFiles(csproj)
                : [document.FilePath];
            AddFiles(files, document, targets);
        }
        else
        {
            var files = CSharpNamespaceHelper.EnumerateSolutionCSharpFiles(_workspaceService.SolutionRoot, document.FilePath);
            if (files.Count == 0 && !string.IsNullOrWhiteSpace(document.FilePath))
            {
                files = [document.FilePath];
            }

            AddFiles(files, document, targets);
        }

        var results = new List<FileTextEdits>();
        foreach (var (filePath, originalText, isActive) in targets)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!isActive && CSharpNamespaceHelper.IsExcludedPath(filePath))
            {
                continue;
            }

            var updated = CleanupText(originalText, filePath, formattingOptions, profile, isActive ? document : null, cancellationToken);
            if (!string.Equals(updated, originalText, StringComparison.Ordinal))
            {
                results.Add(new FileTextEdits(filePath, [new TextEdit(0, originalText.Length, updated)]));
            }
        }

        return results;
    }

    private string CleanupText(
        string originalText,
        string filePath,
        FormattingOptions formattingOptions,
        CodeCleanupProfile profile,
        IDocument? activeDoc,
        CancellationToken cancellationToken)
    {
        var current = originalText;

        // 1. Remove & sort usings (semantic when document is in workspace, syntax sort otherwise).
        if (profile.RemoveAndSortUsings)
        {
            var roslynDoc = activeDoc is not null
                ? _workspaceService.SyncDocument(activeDoc)
                : _workspaceService.GetDocumentByPath(filePath);
            SyntaxNode? root = null;
            SemanticModel? semanticModel = null;
            if (roslynDoc is not null)
            {
                root = roslynDoc.GetSyntaxRootAsync(cancellationToken).GetAwaiter().GetResult();
                semanticModel = roslynDoc.GetSemanticModelAsync(cancellationToken).GetAwaiter().GetResult();
            }
            else
            {
                var parseOptions = CSharpWorkspaceService.CreateParseOptions(_workspaceService.IsStandaloneFileBasedProgram(filePath));
                root = CSharpSyntaxTree.ParseText(current, parseOptions, cancellationToken: cancellationToken).GetRoot(cancellationToken);
            }

            if (root is not null)
            {
                var usingEdits = CSharpUsingCleanupHelper.CreateRemoveAndSortUsingsEdits(root, semanticModel, current, cancellationToken);
                if (usingEdits.Count > 0)
                {
                    current = CSharpNamespaceHelper.ApplyEdits(current, usingEdits);
                }
            }
        }

        // 2. Fix missing / mismatched namespace (NS0001).
        if (profile.FixNamespaces)
        {
            var expectedNs = CSharpNamespaceHelper.ComputeExpectedNamespace(filePath);
            if (!string.IsNullOrWhiteSpace(expectedNs))
            {
                var nsRoot = CSharpSyntaxTree.ParseText(current, CSharpWorkspaceService.CreateParseOptions(_workspaceService.IsStandaloneFileBasedProgram(filePath)), cancellationToken: cancellationToken).GetRoot(cancellationToken);
                var nsEdits = CSharpNamespaceHelper.CreateNamespaceEdits(nsRoot, current, expectedNs);
                if (nsEdits.Count > 0)
                {
                    current = CSharpNamespaceHelper.ApplyEdits(current, nsEdits);
                }
            }
        }

        // 3. Convert block-scoped namespace to file-scoped namespace.
        if (profile.UseFileScopedNamespaces)
        {
            var blockRoot = CSharpSyntaxTree.ParseText(current, CSharpWorkspaceService.CreateParseOptions(_workspaceService.IsStandaloneFileBasedProgram(filePath)), cancellationToken: cancellationToken).GetRoot(cancellationToken);
            var fileScopedEdits = CSharpUsingCleanupHelper.CreateBlockToFileScopedNamespaceEdits(blockRoot, current);
            if (fileScopedEdits.Count > 0)
            {
                current = CSharpNamespaceHelper.ApplyEdits(current, fileScopedEdits);
            }
        }

        // 4. Convert explicit local types to `var` if requested.
        if (profile.UseVar)
        {
            var varRoot = CSharpSyntaxTree.ParseText(current, CSharpWorkspaceService.CreateParseOptions(_workspaceService.IsStandaloneFileBasedProgram(filePath)), cancellationToken: cancellationToken).GetRoot(cancellationToken);
            var varEdits = CSharpRefactoringHelper.CreateUseVarEditsForDocument(varRoot);
            if (varEdits.Count > 0)
            {
                current = CSharpNamespaceHelper.ApplyEdits(current, varEdits);
            }
        }

        // 5. Format document.
        if (profile.FormatDocument)
        {
            var formatted = CSharpDocumentFormatter.Format(current, formattingOptions, cancellationToken);
            return formatted ?? current;
        }

        return current;
    }

    private static void AddFiles(
        IReadOnlyList<string> filePaths,
        IDocument activeDoc,
        List<(string FilePath, string OriginalText, bool IsActive)> targets)
    {
        var activeFull = !string.IsNullOrWhiteSpace(activeDoc.FilePath)
            ? Path.GetFullPath(activeDoc.FilePath)
            : null;
        var addedActive = false;

        foreach (var path in filePaths)
        {
            if (activeFull is not null && string.Equals(Path.GetFullPath(path), activeFull, StringComparison.OrdinalIgnoreCase))
            {
                targets.Add((activeDoc.FilePath!, activeDoc.GetText(), true));
                addedActive = true;
                continue;
            }

            try
            {
                if (File.Exists(path))
                {
                    targets.Add((path, File.ReadAllText(path), false));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Skip unreadable files.
            }
        }

        if (!addedActive && !string.IsNullOrWhiteSpace(activeDoc.FilePath))
        {
            targets.Add((activeDoc.FilePath, activeDoc.GetText(), true));
        }
    }
}
