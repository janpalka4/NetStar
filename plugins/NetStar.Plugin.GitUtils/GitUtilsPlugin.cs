using NetStar.Sdk;

namespace NetStar.Plugin.GitUtils;

public sealed class GitUtilsPlugin : IPlugin
{
    public string Id => "netstar.plugin.gitutils";
    public string Name => "Git Integration";
    public Version Version => new(0, 2, 0);

    private GitToolPanelController? _toolPanel;

    public void Initialize(IPluginContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.RegisterLanguageProvider(new GitUtilsLanguageProvider());
        context.RegisterLanguageProvider(new GitDiffLanguageProvider());

        if (context.Ui is not null)
        {
            _toolPanel = new GitToolPanelController(context.Ui, context.Workspace);
            _toolPanel.Initialize();

            context.Commands.Register(new GitActionCommand(
                "git.togglePanel",
                "Toggle Git Panel",
                () =>
                {
                    _toolPanel.TogglePanel();
                    return Task.CompletedTask;
                }));
            context.Commands.Register(new GitActionCommand(
                "git.refresh",
                "Git: Refresh",
                () => _toolPanel.RefreshAsync()));
            context.Commands.Register(new GitActionCommand(
                "git.stageAll",
                "Git: Stage All",
                () => _toolPanel.RunGitActionAsync(["add", "-A"], "Staged all changes.")));
            context.Commands.Register(new GitActionCommand(
                "git.unstageAll",
                "Git: Unstage All",
                () => _toolPanel.RunGitActionAsync(["reset", "HEAD"], "Unstaged all changes.")));
            context.Commands.Register(new GitActionCommand(
                "git.fetch",
                "Git: Fetch",
                () => _toolPanel.RunGitActionAsync(["fetch"], "Fetch completed.")));
            context.Commands.Register(new GitActionCommand(
                "git.pull",
                "Git: Pull",
                () => _toolPanel.RunGitActionAsync(["pull"], "Pull completed.")));
            context.Commands.Register(new GitActionCommand(
                "git.push",
                "Git: Push",
                () => _toolPanel.RunGitActionAsync(["push"], "Push completed.")));
            context.Commands.Register(new GitActionCommand(
                "git.stash",
                "Git: Stash Changes",
                () => _toolPanel.RunGitActionAsync(["stash", "push"], "Stashed changes.")));
            context.Commands.Register(new GitActionCommand(
                "git.stashPop",
                "Git: Pop Stash",
                () => _toolPanel.RunGitActionAsync(["stash", "pop"], "Applied latest stash.")));
            context.Commands.Register(new GitActionCommand(
                "git.branch.create",
                "Git: Create Branch…",
                () => _toolPanel.CreateBranchAsync()));
        }
    }

    public void Shutdown()
    {
        _toolPanel?.Dispose();
        _toolPanel = null;
    }
}

internal sealed class GitActionCommand(
    string id,
    string title,
    Func<Task> executeAsync) : IIdeCommand
{
    public string Id => id;
    public string Title => title;
    public string? DefaultKeyGesture => null;
    public string? Context => null;

    public bool CanExecute(object? parameter = null) => true;

    public Task ExecuteAsync(object? parameter = null, CancellationToken cancellationToken = default) =>
        executeAsync();
}

public sealed class GitUtilsLanguageProvider : ILanguageProvider
{
    public string LanguageId => "gitutils";

    public IReadOnlyCollection<string> FileExtensions { get; } =
    [
        ".gitignore", ".gitattributes", ".gitmodules", ".gitconfig"
    ];

    public IReadOnlyCollection<string> FileNames { get; } =
    [
        ".gitignore", ".gitattributes", ".gitmodules", ".gitconfig",
        ".mailmap", "COMMIT_EDITMSG", "MERGE_MSG", "TAG_EDITMSG"
    ];

    public ISyntaxHighlightProvider? SyntaxHighlightProvider { get; } = new GitUtilsSyntaxHighlighter();
    public ISemanticHighlightProvider? SemanticHighlightProvider => null;
    public ICompletionProvider? CompletionProvider => null;
    public IDiagnosticProvider? DiagnosticProvider => null;
    public ISignatureHelpProvider? SignatureHelpProvider => null;
    public IGitDiffProvider? GitDiffProvider { get; } = new GitDiffProvider();
    public IGitBlameProvider? GitBlameProvider { get; } = new GitBlameProviderImpl();
}

internal sealed class GitBlameProviderImpl : IGitBlameProvider
{
    public async Task<GitBlameLineInfo?> GetBlameForLineAsync(
        string filePath,
        int lineNumber,
        CancellationToken cancellationToken)
    {
        var info = await GitBlameAndConflictHelper.GetBlameForLineAsync(filePath, lineNumber, cancellationToken).ConfigureAwait(false);
        return info is null ? null : new GitBlameLineInfo(info.CommitHash, info.Author, info.Summary);
    }
}

public sealed class GitUtilsSyntaxHighlighter : ISyntaxHighlightProvider
{
    public IReadOnlyList<HighlightSpan> GetSyntaxHighlights(IDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var text = document.GetText();
        var fileName = Path.GetFileName(document.FilePath);
        var isConfigStyle = string.Equals(fileName, ".gitconfig", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(fileName, ".gitmodules", StringComparison.OrdinalIgnoreCase);

        var spans = new List<HighlightSpan>();
        var len = text.Length;
        var lineStart = 0;

        while (lineStart < len)
        {
            var lineEnd = lineStart;
            while (lineEnd < len && text[lineEnd] != '\n' && text[lineEnd] != '\r')
            {
                lineEnd++;
            }

            HighlightLine(text, lineStart, lineEnd, isConfigStyle, spans);

            if (lineEnd < len && text[lineEnd] == '\r' && lineEnd + 1 < len && text[lineEnd + 1] == '\n')
            {
                lineStart = lineEnd + 2;
            }
            else
            {
                lineStart = lineEnd + 1;
            }
        }

        return spans;
    }

    private static void HighlightLine(string text, int start, int end, bool isConfigStyle, List<HighlightSpan> spans)
    {
        var i = start;
        while (i < end && (text[i] == ' ' || text[i] == '\t'))
        {
            i++;
        }

        if (i >= end)
        {
            return;
        }

        // Comment # ... (or ; in .gitconfig)
        if (text[i] == '#' || (isConfigStyle && text[i] == ';'))
        {
            spans.Add(new HighlightSpan(i, end - i, HighlightClassifications.Comment));
            return;
        }

        // Section header [core] / [submodule "foo"]
        if (isConfigStyle && text[i] == '[')
        {
            var close = text.IndexOf(']', i + 1, end - (i + 1));
            var spanEnd = close >= 0 ? close + 1 : end;
            spans.Add(new HighlightSpan(i, spanEnd - i, HighlightClassifications.Tag));
            return;
        }

        // Key = value in .gitconfig / .gitmodules
        if (isConfigStyle)
        {
            var eq = text.IndexOf('=', i, end - i);
            if (eq > i)
            {
                var keyEnd = eq;
                while (keyEnd > i && char.IsWhiteSpace(text[keyEnd - 1]))
                {
                    keyEnd--;
                }

                if (keyEnd > i)
                {
                    spans.Add(new HighlightSpan(i, keyEnd - i, HighlightClassifications.Property));
                }

                spans.Add(new HighlightSpan(eq, 1, HighlightClassifications.Punctuation));

                var valStart = eq + 1;
                while (valStart < end && char.IsWhiteSpace(text[valStart]))
                {
                    valStart++;
                }

                if (valStart < end)
                {
                    spans.Add(new HighlightSpan(valStart, end - valStart, HighlightClassifications.String));
                }

                return;
            }
        }

        // Negation pattern !foo
        if (text[i] == '!')
        {
            spans.Add(new HighlightSpan(i, 1, HighlightClassifications.Keyword));
            i++;
        }

        // Glob wildcards and path segments for .gitignore / .gitattributes
        var isDirPattern = end > i && text[end - 1] == '/';
        var segStart = i;
        while (i < end)
        {
            var c = text[i];
            if (c is '*' or '?')
            {
                if (i > segStart && isDirPattern)
                {
                    spans.Add(new HighlightSpan(segStart, i - segStart, HighlightClassifications.Type));
                }

                var wStart = i;
                while (i < end && text[i] is '*' or '?')
                {
                    i++;
                }

                spans.Add(new HighlightSpan(wStart, i - wStart, HighlightClassifications.Method));
                segStart = i;
                continue;
            }

            if (c == '[')
            {
                var close = text.IndexOf(']', i + 1, end - (i + 1));
                if (close > i)
                {
                    if (i > segStart && isDirPattern)
                    {
                        spans.Add(new HighlightSpan(segStart, i - segStart, HighlightClassifications.Type));
                    }

                    spans.Add(new HighlightSpan(i, close - i + 1, HighlightClassifications.Method));
                    i = close + 1;
                    segStart = i;
                    continue;
                }
            }

            i++;
        }

        if (isDirPattern && end > segStart)
        {
            spans.Add(new HighlightSpan(segStart, end - segStart, HighlightClassifications.Type));
        }
    }
}
