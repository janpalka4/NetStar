using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using NetStar.Sdk;

namespace NetStar.Plugin.CSharp;

/// <summary>
/// Roslyn signature help provider pro C#.
/// Zobrazuje parametry volané metody nebo konstruktoru a zvýrazňuje aktivní parametr podle pozice kurzoru.
/// </summary>
public sealed class CSharpSignatureHelpProvider : ISignatureHelpProvider
{
    private readonly CSharpWorkspaceService _workspaceService;

    private static readonly SymbolDisplayFormat SignatureFormat = new(
        globalNamespaceStyle: SymbolDisplayGlobalNamespaceStyle.Omitted,
        typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameOnly,
        genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters,
        memberOptions: SymbolDisplayMemberOptions.IncludeParameters
                       | SymbolDisplayMemberOptions.IncludeType
                       | SymbolDisplayMemberOptions.IncludeContainingType,
        parameterOptions: SymbolDisplayParameterOptions.IncludeType
                          | SymbolDisplayParameterOptions.IncludeName
                          | SymbolDisplayParameterOptions.IncludeParamsRefOut
                          | SymbolDisplayParameterOptions.IncludeDefaultValue
                          | SymbolDisplayParameterOptions.IncludeOptionalBrackets,
        miscellaneousOptions: SymbolDisplayMiscellaneousOptions.UseSpecialTypes
                              | SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    public CSharpSignatureHelpProvider(CSharpWorkspaceService workspaceService)
    {
        _workspaceService = workspaceService ?? throw new ArgumentNullException(nameof(workspaceService));
    }

    public async Task<SignatureHelpResult?> GetSignatureHelpAsync(
        IDocument document,
        int position,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        cancellationToken.ThrowIfCancellationRequested();

        var text = document.GetText();
        var clampedPos = Math.Clamp(position, 0, text.Length);

        var roslynDocument = _workspaceService.SyncDocument(document);
        var root = await roslynDocument.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        var semanticModel = await roslynDocument.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
        if (root is null || semanticModel is null)
        {
            return null;
        }

        var token = root.FindToken(Math.Max(0, clampedPos > 0 ? clampedPos - 1 : 0));
        var argList = FindEnclosingArgumentList(token.Parent, clampedPos);
        if (argList is null)
        {
            return null;
        }

        var activeParameter = CountCommasBefore(argList, clampedPos);
        var (formattedOverloads, activeOverloadIndex) = ResolveMethodOverloads(argList, semanticModel, activeParameter, cancellationToken);
        if (formattedOverloads.Count == 0)
        {
            return null;
        }

        return new SignatureHelpResult(
            formattedOverloads[activeOverloadIndex],
            activeParameter,
            formattedOverloads,
            activeOverloadIndex);
    }

    private static ArgumentListSyntax? FindEnclosingArgumentList(SyntaxNode? node, int position)
    {
        var current = node;
        while (current is not null)
        {
            if (current is ArgumentListSyntax argList &&
                position > argList.OpenParenToken.SpanStart &&
                (argList.CloseParenToken.IsMissing || position <= argList.CloseParenToken.SpanStart))
            {
                return argList;
            }

            current = current.Parent;
        }

        return null;
    }

    private static int CountCommasBefore(ArgumentListSyntax argList, int position)
    {
        var count = 0;
        foreach (var sep in argList.Arguments.GetSeparators())
        {
            if (sep.SpanStart < position)
            {
                count++;
            }
        }

        return count;
    }

    private static (IReadOnlyList<string> Overloads, int ActiveIndex) ResolveMethodOverloads(
        ArgumentListSyntax argList,
        SemanticModel semanticModel,
        int activeParameter,
        CancellationToken cancellationToken)
    {
        var parent = argList.Parent;
        if (parent is null)
        {
            return ([], 0);
        }

        // Nejdříve zkusíme přesný symbol z GetSymbolInfo.
        var info = semanticModel.GetSymbolInfo(parent, cancellationToken);
        var overloads = new List<IMethodSymbol>();

        if (info.Symbol is IMethodSymbol exact)
        {
            overloads.Add(exact);
        }

        foreach (var candidate in info.CandidateSymbols.OfType<IMethodSymbol>())
        {
            if (!overloads.Any(o => SymbolEqualityComparer.Default.Equals(o, candidate)))
            {
                overloads.Add(candidate);
            }
        }

        // Pokud není přetížení zřejmé z rozpracovaného volání (např. `Console.WriteLine(`),
        // dohledáme všechna dostupná přetížení přes MemberGroup.
        if (parent is InvocationExpressionSyntax invocation)
        {
            foreach (var mg in semanticModel.GetMemberGroup(invocation.Expression, cancellationToken).OfType<IMethodSymbol>())
            {
                if (!overloads.Any(o => SymbolEqualityComparer.Default.Equals(o, mg)))
                {
                    overloads.Add(mg);
                }
            }
        }
        else if (parent is ObjectCreationExpressionSyntax creation &&
                 semanticModel.GetTypeInfo(creation.Type, cancellationToken).Type is INamedTypeSymbol createdType)
        {
            foreach (var ctor in createdType.InstanceConstructors)
            {
                if (ctor.DeclaredAccessibility is Accessibility.Public or Accessibility.Internal &&
                    !overloads.Any(o => SymbolEqualityComparer.Default.Equals(o, ctor)))
                {
                    overloads.Add(ctor);
                }
            }
        }

        if (overloads.Count == 0)
        {
            return ([], 0);
        }

        var ordered = overloads
            .OrderBy(m => m.Parameters.Length)
            .ThenBy(m => m.ToDisplayString(SignatureFormat), StringComparer.Ordinal)
            .ToList();

        var formatted = ordered
            .Select(m => m.ToDisplayString(SignatureFormat))
            .Distinct(StringComparer.Ordinal)
            .ToList();

        var requiredParams = Math.Max(argList.Arguments.Count, activeParameter + 1);
        var bestSymbol = (info.Symbol as IMethodSymbol)
            ?? ordered.FirstOrDefault(m => m.Parameters.Length == requiredParams)
            ?? ordered.FirstOrDefault(m =>
                m.Parameters.Length >= requiredParams ||
                (m.Parameters.Length > 0 && m.Parameters[^1].IsParams))
            ?? ordered[0];

        var bestFormatted = bestSymbol.ToDisplayString(SignatureFormat);
        var activeIndex = Math.Max(0, formatted.IndexOf(bestFormatted));
        return (formatted, activeIndex);
    }
}
