using NetStar.Sdk;

namespace NetStar.Plugin.Sql.Language;

public sealed class SqlLanguageProvider(Func<IReadOnlyList<DbDatabaseNode>> catalogAccessor) : ILanguageProvider
{
    private readonly SqlSyntaxHighlighter _syntax = new();
    private readonly SqlSemanticHighlightProvider _semantic = new(catalogAccessor);
    private readonly SqlCompletionProvider _completion = new(catalogAccessor);
    private readonly SqlDiagnosticProvider _diagnostics = new();
    private readonly SqlDocumentFormatter _formatter = new();

    public string LanguageId => "sql";
    public IReadOnlyCollection<string> FileExtensions { get; } =
    [
        ".sql", ".pgsql", ".psql", ".tsql", ".plsql", ".pks", ".pkb", ".mysql", ".sqlite", ".db2"
    ];
    public int Priority => 20;

    public ISyntaxHighlightProvider? SyntaxHighlightProvider => _syntax;
    public ISemanticHighlightProvider? SemanticHighlightProvider => _semantic;
    public ICompletionProvider? CompletionProvider => _completion;
    public IDiagnosticProvider? DiagnosticProvider => _diagnostics;
    public ISignatureHelpProvider? SignatureHelpProvider => null;
    public IDocumentFormattingProvider? FormattingProvider => _formatter;

    public void NotifySchemaChanged() => _semantic.NotifySchemaChanged();
}
