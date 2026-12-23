using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using NetStar.Sdk;

namespace NetStar.Plugin.CSharp;

public sealed class CSharpNamespaceMoveAdjuster : INamespaceMoveAdjuster
{
    public Task<IReadOnlyList<FileTextEdits>> PlanNamespaceAdjustAsync(
        string oldFilePath,
        string newFilePath,
        string? solutionRoot,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var files = CSharpNamespaceHelper.EnumerateSolutionCSharpFiles(solutionRoot, newFilePath);
        var plan = CSharpNamespaceHelper.CreateMoveFileNamespacePlan(oldFilePath, newFilePath, files);
        return Task.FromResult(plan);
    }
}

/// <summary>
/// Shared helpers for computing expected C# namespaces from <c>.csproj</c> + folder structure,
/// generating initial templates for new <c>.cs</c> files, validating namespace declarations,
/// and producing minimal text edits to fix missing or mismatched namespaces.
/// </summary>
public static class CSharpNamespaceHelper
{
    public const string NamespaceMismatchDiagnosticId = "NS0001";

    private static readonly Regex RootNamespaceRegex = new(
        @"<RootNamespace>\s*([^<]+?)\s*</RootNamespace>",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex XmlCommentRegex = new(
        @"<!--.*?-->",
        RegexOptions.Singleline | RegexOptions.Compiled);

    public static bool IsExcludedPath(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !Path.IsPathRooted(filePath))
        {
            return true;
        }

        string normalized;
        try
        {
            normalized = Path.GetFullPath(filePath).Replace('\\', '/');
        }
        catch
        {
            normalized = filePath.Replace('\\', '/');
        }

        if (normalized.Contains("/scratches/", StringComparison.OrdinalIgnoreCase) ||
            normalized.Contains("/obj/", StringComparison.OrdinalIgnoreCase) ||
            normalized.Contains("/bin/", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var fileName = Path.GetFileName(normalized);
        return fileName.EndsWith(".g.cs", StringComparison.OrdinalIgnoreCase) ||
               fileName.EndsWith(".g.i.cs", StringComparison.OrdinalIgnoreCase) ||
               fileName.EndsWith(".designer.cs", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(fileName, "AssemblyInfo.cs", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(fileName, "GlobalUsings.cs", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Walks up parent directories from <paramref name="filePath"/> to locate the nearest <c>.csproj</c>.
    /// </summary>
    public static string? FindProjectFile(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return null;
        }

        string? dir;
        try
        {
            var full = Path.GetFullPath(filePath);
            dir = Directory.Exists(full) ? full : Path.GetDirectoryName(full);
        }
        catch
        {
            return null;
        }

        while (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
        {
            try
            {
                var csprojs = Directory.EnumerateFiles(dir, "*.csproj", SearchOption.TopDirectoryOnly)
                    .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                    .FirstOrDefault();
                if (csprojs is not null)
                {
                    return csprojs;
                }
            }
            catch
            {
                return null;
            }

            dir = Path.GetDirectoryName(dir);
        }

        return null;
    }

    /// <summary>
    /// Reads <c>&lt;RootNamespace&gt;</c> from a <c>.csproj</c>, falling back to the project file name.
    /// </summary>
    public static string ReadRootNamespace(string csprojPath)
    {
        var fallback = SanitizeIdentifier(Path.GetFileNameWithoutExtension(csprojPath));
        try
        {
            var content = File.ReadAllText(csprojPath);
            content = XmlCommentRegex.Replace(content, string.Empty);
            var match = RootNamespaceRegex.Match(content);
            if (match.Success)
            {
                var value = match.Groups[1].Value.Trim();
                if (!string.IsNullOrWhiteSpace(value))
                {
                    return value;
                }
            }
        }
        catch
        {
            // Fall back to project name.
        }

        return fallback;
    }

    /// <summary>
    /// Computes the expected namespace for <paramref name="filePath"/> based on the nearest <c>.csproj</c>
    /// and relative folder structure. Returns <c>null</c> if no project file is found or the file is excluded.
    /// </summary>
    public static string? ComputeExpectedNamespace(string? filePath)
    {
        if (IsExcludedPath(filePath))
        {
            return null;
        }

        var csprojPath = FindProjectFile(filePath);
        if (csprojPath is null)
        {
            return null;
        }

        var projectDir = Path.GetDirectoryName(csprojPath);
        var fileDir = Path.GetDirectoryName(Path.GetFullPath(filePath!));
        if (string.IsNullOrWhiteSpace(projectDir) || string.IsNullOrWhiteSpace(fileDir))
        {
            return ReadRootNamespace(csprojPath);
        }

        var rootNs = ReadRootNamespace(csprojPath);
        var relDir = Path.GetRelativePath(projectDir, fileDir);
        if (string.IsNullOrWhiteSpace(relDir) || relDir == ".")
        {
            return rootNs;
        }

        var segments = relDir
            .Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries)
            .Select(SanitizeIdentifier)
            .Where(s => !string.IsNullOrEmpty(s))
            .ToList();

        return segments.Count == 0
            ? rootNs
            : $"{rootNs}.{string.Join('.', segments)}";
    }

    /// <summary>
    /// Extracts a valid C# type identifier from a file name (e.g. <c>OrderService.cs</c> -&gt; <c>OrderService</c>,
    /// <c>MainWindow.axaml.cs</c> -&gt; <c>MainWindow</c>).
    /// </summary>
    public static string GetTypeNameFromFileName(string filePath)
    {
        var fileName = Path.GetFileName(filePath);
        if (fileName.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
        {
            fileName = fileName[..^3];
        }

        var dotIndex = fileName.IndexOf('.');
        if (dotIndex > 0)
        {
            fileName = fileName[..dotIndex];
        }

        var sanitized = SanitizeIdentifier(fileName);
        return string.IsNullOrWhiteSpace(sanitized) ? "NewClass" : sanitized;
    }

    public static string BuildFileTemplate(string filePath, string? workspaceRoot = null)
    {
        var typeName = GetTypeNameFromFileName(filePath);
        var isInterface = typeName.Length >= 2 &&
                          typeName[0] == 'I' &&
                          char.IsUpper(typeName[1]);
        var keyword = isInterface ? "interface" : "class";

        var expectedNs = ComputeExpectedNamespace(filePath);
        if (string.IsNullOrWhiteSpace(expectedNs) && !string.IsNullOrWhiteSpace(workspaceRoot))
        {
            var relDir = Path.GetDirectoryName(Path.GetRelativePath(workspaceRoot, Path.GetFullPath(filePath)));
            var rootName = SanitizeIdentifier(new DirectoryInfo(workspaceRoot).Name);
            if (!string.IsNullOrWhiteSpace(rootName))
            {
                if (string.IsNullOrWhiteSpace(relDir) || relDir == ".")
                {
                    expectedNs = rootName;
                }
                else
                {
                    var segments = relDir
                        .Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries)
                        .Select(SanitizeIdentifier)
                        .Where(s => !string.IsNullOrEmpty(s));
                    expectedNs = $"{rootName}.{string.Join('.', segments)}";
                }
            }
        }

        var sb = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(expectedNs))
        {
            sb.Append("namespace ").Append(expectedNs).AppendLine(";");
            sb.AppendLine();
        }

        sb.Append("public ").Append(keyword).Append(' ').AppendLine(typeName);
        sb.AppendLine("{");
        sb.AppendLine("}");
        return sb.ToString();
    }

    public static string SanitizeIdentifier(string segment)
    {
        if (string.IsNullOrWhiteSpace(segment))
        {
            return string.Empty;
        }

        var sb = new StringBuilder(segment.Length);
        foreach (var ch in segment.Trim())
        {
            if (char.IsLetterOrDigit(ch) || ch == '_')
            {
                sb.Append(ch);
            }
            else if (ch is '-' or ' ')
            {
                sb.Append('_');
            }
        }

        if (sb.Length == 0)
        {
            return string.Empty;
        }

        if (char.IsDigit(sb[0]))
        {
            sb.Insert(0, '_');
        }

        return sb.ToString();
    }

    /// <summary>
    /// Inspects a C# syntax tree for missing or mismatched namespace declaration.
    /// Returns a <see cref="DiagnosticItem"/> with ID <see cref="NamespaceMismatchDiagnosticId"/> when invalid, or <c>null</c> when valid.
    /// </summary>
    public static DiagnosticItem? GetNamespaceDiagnostic(SyntaxNode root, string? filePath)
    {
        var expectedNs = ComputeExpectedNamespace(filePath);
        if (string.IsNullOrWhiteSpace(expectedNs))
        {
            return null;
        }

        if (root is not CompilationUnitSyntax unit)
        {
            return null;
        }

        var namespaces = unit.Members.OfType<BaseNamespaceDeclarationSyntax>().ToList();
        if (namespaces.Count > 0)
        {
            var firstNs = namespaces[0];
            var actualNs = firstNs.Name.ToString();
            if (!string.Equals(actualNs, expectedNs, StringComparison.Ordinal))
            {
                return new DiagnosticItem(
                    NamespaceMismatchDiagnosticId,
                    $"Namespace '{actualNs}' does not match expected namespace '{expectedNs}'.",
                    firstNs.Name.SpanStart,
                    firstNs.Name.Span.Length,
                    NetStar.Sdk.DiagnosticSeverity.Warning);
            }

            return null;
        }

        // Ignore files with only top-level statements (e.g. Program.cs) or no type declarations.
        var firstType = unit.Members.OfType<BaseTypeDeclarationSyntax>().FirstOrDefault()
                        ?? (MemberDeclarationSyntax?)unit.Members.OfType<DelegateDeclarationSyntax>().FirstOrDefault();
        if (firstType is null)
        {
            return null;
        }

        var (spanStart, spanLength) = firstType switch
        {
            BaseTypeDeclarationSyntax t => (t.Identifier.SpanStart, t.Identifier.Span.Length),
            DelegateDeclarationSyntax d => (d.Identifier.SpanStart, d.Identifier.Span.Length),
            _ => (firstType.SpanStart, 0)
        };

        return new DiagnosticItem(
            NamespaceMismatchDiagnosticId,
            $"File is missing a namespace declaration. Expected namespace '{expectedNs}'.",
            spanStart,
            spanLength,
            NetStar.Sdk.DiagnosticSeverity.Warning);
    }

    /// <summary>
    /// Creates text edits that fix a missing or mismatched namespace declaration in <paramref name="root"/>.
    /// </summary>
    public static IReadOnlyList<TextEdit> CreateNamespaceEdits(SyntaxNode root, string text, string expectedNamespace)
    {
        if (root is not CompilationUnitSyntax unit || string.IsNullOrWhiteSpace(expectedNamespace))
        {
            return [];
        }

        var namespaces = unit.Members.OfType<BaseNamespaceDeclarationSyntax>().ToList();
        if (namespaces.Count > 0)
        {
            var firstNs = namespaces[0];
            var actualNs = firstNs.Name.ToString();
            if (string.Equals(actualNs, expectedNamespace, StringComparison.Ordinal))
            {
                return [];
            }

            return [new TextEdit(firstNs.Name.SpanStart, firstNs.Name.Span.Length, expectedNamespace)];
        }

        var firstMember = unit.Members.FirstOrDefault(m =>
            m is BaseTypeDeclarationSyntax or DelegateDeclarationSyntax);
        if (firstMember is null)
        {
            return [];
        }

        var lineEnding = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var insertOffset = firstMember.SpanStart;

        // Place namespace before attributes/doc comments on the first type declaration?
        // Actually keeping insertOffset at SpanStart places it cleanly before the declaration line.
        var insertText = $"namespace {expectedNamespace};{lineEnding}{lineEnding}";
        if (insertOffset > 0 && text[insertOffset - 1] != '\n')
        {
            insertText = $"{lineEnding}{lineEnding}{insertText}";
        }

        return [new TextEdit(insertOffset, 0, insertText)];
    }

    public static IReadOnlyList<string> EnumerateProjectCSharpFiles(string projectFilePath)
    {
        var projectDir = Path.GetDirectoryName(projectFilePath);
        if (string.IsNullOrWhiteSpace(projectDir) || !Directory.Exists(projectDir))
        {
            return [];
        }

        return CSharpAnalysisCache.DiscoverCSharpFiles(projectDir);
    }

    public static IReadOnlyList<string> EnumerateSolutionCSharpFiles(string? solutionRoot, string? fallbackFilePath)
    {
        if (!string.IsNullOrWhiteSpace(solutionRoot) && Directory.Exists(solutionRoot))
        {
            return CSharpAnalysisCache.DiscoverCSharpFiles(solutionRoot);
        }

        var csproj = FindProjectFile(fallbackFilePath);
        if (csproj is not null)
        {
            return EnumerateProjectCSharpFiles(csproj);
        }

        return [];
    }

    public static string ApplyEdits(string text, IReadOnlyList<TextEdit> edits)
    {
        var updated = text;
        foreach (var edit in edits.OrderByDescending(e => e.Start))
        {
            var clampedStart = Math.Clamp(edit.Start, 0, updated.Length);
            var clampedLen = Math.Clamp(edit.Length, 0, updated.Length - clampedStart);
            updated = updated.Remove(clampedStart, clampedLen).Insert(clampedStart, edit.NewText);
        }

        return updated;
    }

    /// <summary>
    /// Computes namespace and <c>using</c> directive adjustments when a <c>.cs</c> file is moved
    /// to a new folder within the solution.
    /// </summary>
    public static IReadOnlyList<FileTextEdits> CreateMoveFileNamespacePlan(
        string oldFilePath,
        string newFilePath,
        IReadOnlyList<string> solutionFiles)
    {
        var oldNs = ComputeExpectedNamespace(oldFilePath);
        var newNs = ComputeExpectedNamespace(newFilePath);
        if (string.IsNullOrWhiteSpace(oldNs) || string.IsNullOrWhiteSpace(newNs) ||
            string.Equals(oldNs, newNs, StringComparison.Ordinal))
        {
            return [];
        }

        var results = new List<FileTextEdits>();
        if (File.Exists(newFilePath))
        {
            var movedText = File.ReadAllText(newFilePath);
            var movedRoot = CSharpSyntaxTree.ParseText(movedText).GetRoot();
            var nsEdits = CreateNamespaceEdits(movedRoot, movedText, newNs);
            if (nsEdits.Count > 0)
            {
                results.Add(new FileTextEdits(newFilePath, nsEdits));
            }
        }

        foreach (var path in solutionFiles)
        {
            if (string.Equals(Path.GetFullPath(path), Path.GetFullPath(newFilePath), StringComparison.OrdinalIgnoreCase) ||
                !File.Exists(path))
            {
                continue;
            }

            var text = File.ReadAllText(path);
            if (!text.Contains(oldNs, StringComparison.Ordinal))
            {
                continue;
            }

            var root = CSharpSyntaxTree.ParseText(text).GetRoot();
            if (root is not CompilationUnitSyntax unit)
            {
                continue;
            }

            var edits = new List<TextEdit>();
            foreach (var u in unit.Usings)
            {
                if (string.Equals(u.Name?.ToString(), oldNs, StringComparison.Ordinal))
                {
                    edits.Add(new TextEdit(u.Name!.SpanStart, u.Name.Span.Length, newNs));
                }
            }

            if (edits.Count > 0)
            {
                results.Add(new FileTextEdits(path, edits.OrderByDescending(e => e.Start).ToList()));
            }
        }

        return results;
    }
}
