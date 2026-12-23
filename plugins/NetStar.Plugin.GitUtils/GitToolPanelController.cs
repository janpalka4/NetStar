using System.Collections.Concurrent;
using System.Diagnostics;
using NetStar.Sdk;

namespace NetStar.Plugin.GitUtils;

public sealed record GitBranchInfo(string Name, string CommitHash, bool IsCurrent, bool IsRemote);

/// <summary>
/// Standalone Git integration controller built entirely on top of <see cref="IUiService"/>
/// and the declarative <see cref="UiElement"/> contracts in <c>NetStar.Sdk</c>.
/// Provides a scrollable, grouped tool window, Explorer context menu items, diff/blame viewer,
/// and a confirmation prompt when new files are created inside a Git repository.
/// </summary>
public sealed class GitToolPanelController : IDisposable
{
    public const string PanelId = "netstar.plugin.git.panel";
    public const string MenuItemId = "netstar.plugin.git.menu.toggle";

    private const string BranchKey = "git.branch";
    private const string SummaryKey = "git.summary";
    private const string CommitInputKey = "git.commitMessage";
    private const string ContentListKey = "git.content";
    private const string StatusKey = "git.status";

    private const string CtxAddId = "netstar.plugin.git.ctx.add";
    private const string CtxDiffId = "netstar.plugin.git.ctx.diff";
    private const string CtxStageId = "netstar.plugin.git.ctx.stage";
    private const string CtxUnstageId = "netstar.plugin.git.ctx.unstage";
    private const string CtxRevertId = "netstar.plugin.git.ctx.revert";
    private const string CtxBlameId = "netstar.plugin.git.ctx.blame";
    private const string CtxCopyRelId = "netstar.plugin.git.ctx.copyRel";

    private readonly IUiService _ui;
    private readonly IWorkspaceContext? _workspace;
    private readonly ConcurrentDictionary<string, string> _statusByRelPath = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, byte> _promptedNewFiles = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _promptGate = new(1, 1);

    private IUiPanelHandle? _panelHandle;
    private string? _rootPath;
    private string _commitMessage = string.Empty;
    private bool _isGitRepo;

    public GitToolPanelController(IUiService ui, IWorkspaceContext? workspace)
    {
        _ui = ui ?? throw new ArgumentNullException(nameof(ui));
        _workspace = workspace;
        _rootPath = workspace?.RootPath;
    }

    public void Initialize()
    {
        _panelHandle = _ui.RegisterPanel(new UiPanelDescriptor(
            PanelId,
            "Git",
            UiDockZone.Left,
            DefaultVisible: false,
            _ => BuildView()));

        _ui.RegisterMenuItem(new UiMenuItemRegistration(
            MenuItemId,
            "View",
            "Git",
            () =>
            {
                _panelHandle.Toggle();
                return Task.CompletedTask;
            }));

        RegisterContextMenuItems();

        if (_workspace is not null)
        {
            _workspace.WorkspaceOpened += OnWorkspaceOpened;
            _workspace.WorkspaceClosed += OnWorkspaceClosed;
            _workspace.FilesChanged += OnWorkspaceFilesChanged;
        }

        if (!string.IsNullOrWhiteSpace(_rootPath))
        {
            _ = RefreshAsync();
        }
    }

    public void Dispose()
    {
        if (_workspace is not null)
        {
            _workspace.WorkspaceOpened -= OnWorkspaceOpened;
            _workspace.WorkspaceClosed -= OnWorkspaceClosed;
            _workspace.FilesChanged -= OnWorkspaceFilesChanged;
        }

        _ui.UnregisterContextMenuItem(CtxAddId);
        _ui.UnregisterContextMenuItem(CtxDiffId);
        _ui.UnregisterContextMenuItem(CtxStageId);
        _ui.UnregisterContextMenuItem(CtxUnstageId);
        _ui.UnregisterContextMenuItem(CtxRevertId);
        _ui.UnregisterContextMenuItem(CtxBlameId);
        _ui.UnregisterContextMenuItem(CtxCopyRelId);
        _ui.UnregisterMenuItem(MenuItemId);
        _ui.UnregisterPanel(PanelId);
        _panelHandle = null;
        _promptGate.Dispose();
    }

    public void TogglePanel() => _panelHandle?.Toggle();

    public void SetRootPath(string? rootPath)
    {
        _rootPath = rootPath;
        _promptedNewFiles.Clear();
        _statusByRelPath.Clear();
        _isGitRepo = false;
        _ = RefreshAsync();
    }

    public UiElement BuildView()
    {
        var branchRow = new UiGrid(
            ["*", "Auto"],
            ["Auto"],
            [
                new UiGridChild(
                    new UiStack(
                        [
                            new UiText("No repo", FontSize: 12, Bold: true, TrimEllipsis: true, Key: BranchKey),
                            new UiText("", FontSize: 11, Muted: true, Key: SummaryKey)
                        ],
                        Orientation: UiOrientation.Horizontal,
                        Spacing: 8,
                        VerticalAlignment: UiAlignment.Center),
                    Column: 0),
                new UiGridChild(
                    new UiStack(
                        [
                            new UiButton("↻", () => RefreshAsync(), UiButtonVariant.Ghost, FontSize: 13, Padding: UiThickness.Symmetric(7, 3), Tooltip: "Refresh Git status"),
                            new UiButton("Fetch", () => RunGitActionAsync(["fetch"], "Fetch completed."), UiButtonVariant.Ghost, FontSize: 11, Padding: UiThickness.Symmetric(7, 3), Tooltip: "Fetch from remote"),
                            new UiButton("Pull", () => RunGitActionAsync(["pull"], "Pull completed."), UiButtonVariant.Ghost, FontSize: 11, Padding: UiThickness.Symmetric(7, 3), Tooltip: "Pull from remote"),
                            new UiButton("Push", () => RunGitActionAsync(["push"], "Push completed."), UiButtonVariant.Ghost, FontSize: 11, Padding: UiThickness.Symmetric(7, 3), Tooltip: "Push to remote")
                        ],
                        Orientation: UiOrientation.Horizontal,
                        Spacing: 2),
                    Column: 1)
            ]);

        var quickActionsRow = new UiStack(
            [
                new UiButton("Stage All", () => RunGitActionAsync(["add", "-A"], "Staged all changes."), UiButtonVariant.Secondary, FontSize: 11, Padding: UiThickness.Symmetric(8, 3)),
                new UiButton("Unstage All", () => RunGitActionAsync(["reset", "HEAD"], "Unstaged all changes."), UiButtonVariant.Ghost, FontSize: 11, Padding: UiThickness.Symmetric(8, 3)),
                new UiButton("Stash", () => RunGitActionAsync(["stash", "push"], "Stashed changes."), UiButtonVariant.Ghost, FontSize: 11, Padding: UiThickness.Symmetric(8, 3)),
                new UiButton("Pop", () => RunGitActionAsync(["stash", "pop"], "Applied latest stash."), UiButtonVariant.Ghost, FontSize: 11, Padding: UiThickness.Symmetric(8, 3))
            ],
            Orientation: UiOrientation.Horizontal,
            Spacing: 4,
            Margin: new UiThickness(0, 6, 0, 0));

        var commitRow = new UiGrid(
            ["*", "Auto"],
            ["Auto"],
            [
                new UiGridChild(
                    new UiTextInput(
                        Text: _commitMessage,
                        Placeholder: "Commit message...",
                        OnTextChanged: text => _commitMessage = text,
                        OnSubmit: async _ => await CommitAsync(),
                        Key: CommitInputKey),
                    Column: 0),
                new UiGridChild(
                    new UiButton(
                        "Commit",
                        () => CommitAsync(),
                        UiButtonVariant.Primary,
                        FontSize: 11.5,
                        Padding: UiThickness.Symmetric(12, 4),
                        Margin: new UiThickness(6, 0, 0, 0)),
                    Column: 1)
            ],
            Margin: new UiThickness(0, 6, 0, 0));

        var header = new UiBorder(
            new UiStack([branchRow, quickActionsRow, commitRow], Spacing: 0),
            Padding: UiThickness.Symmetric(10, 8),
            BorderThickness: new UiThickness(0, 0, 0, 1),
            UseCardBackground: true);

        var contentList = new UiStack(
            [new UiEmptyState("Open a Git repository.")],
            Spacing: 6,
            Key: ContentListKey);

        var scroll = new UiScrollView(contentList, Padding: UiThickness.Symmetric(8, 8), HorizontalScroll: false);

        var footer = new UiBorder(
            new UiText("Open a Git repository.", FontSize: 11, Muted: true, TrimEllipsis: true, Key: StatusKey),
            Padding: UiThickness.Symmetric(10, 5),
            BorderThickness: new UiThickness(0, 1, 0, 0),
            UseCardBackground: true);

        return new UiGrid(
            ["*"],
            ["Auto", "*", "Auto"],
            [
                new UiGridChild(header, Row: 0),
                new UiGridChild(scroll, Row: 1),
                new UiGridChild(footer, Row: 2)
            ]);
    }

    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        var root = _rootPath;
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
        {
            _isGitRepo = false;
            _statusByRelPath.Clear();
            _panelHandle?.SetText(BranchKey, "No repo");
            _panelHandle?.SetText(SummaryKey, string.Empty);
            _panelHandle?.ReplaceChildren(ContentListKey, [new UiEmptyState("Open a Git repository.")]);
            _panelHandle?.SetText(StatusKey, "Open a Git repository.");
            return;
        }

        var (branchCode, branchOut) = await RunGitAsync(["rev-parse", "--abbrev-ref", "HEAD"], root, cancellationToken).ConfigureAwait(false);
        var (statusCode, statusOut) = await RunGitAsync(["status", "--porcelain"], root, cancellationToken).ConfigureAwait(false);
        var (branchesCode, branchesOut) = await RunGitAsync(["branch", "-a", "--format=%(HEAD)%09%(refname:short)%09%(objectname:short)"], root, cancellationToken).ConfigureAwait(false);
        var (logCode, logOut) = await RunGitAsync(["log", "-n", "8", "--pretty=format:%h%x09%s%x09%an"], root, cancellationToken).ConfigureAwait(false);

        if (statusCode != 0)
        {
            _isGitRepo = false;
            _statusByRelPath.Clear();
            _panelHandle?.SetText(BranchKey, "No repo");
            _panelHandle?.SetText(SummaryKey, string.Empty);
            _panelHandle?.ReplaceChildren(ContentListKey, [new UiEmptyState("Not a Git repository.")]);
            _panelHandle?.SetText(StatusKey, "Not a Git repository.");
            return;
        }

        _isGitRepo = true;
        var branchLabel = branchCode == 0 ? $"⎇ {branchOut.Trim()}" : "⎇ HEAD";
        var entries = ParseStatus(statusOut);

        _statusByRelPath.Clear();
        var staged = new List<(string Code, string File)>();
        var changes = new List<(string Code, string File)>();
        var untracked = new List<(string Code, string File)>();

        foreach (var entry in entries)
        {
            _statusByRelPath[NormalizeRelPath(entry.File)] = entry.Code;
            if (entry.Code == "??")
            {
                untracked.Add(entry);
            }
            else
            {
                if (entry.Code[0] is not ' ' and not '?')
                {
                    staged.Add(entry);
                }

                if (entry.Code.Length > 1 && entry.Code[1] is not ' ' and not '?')
                {
                    changes.Add(entry);
                }
            }
        }

        var sections = new List<UiElement>();

        if (staged.Count > 0)
        {
            sections.Add(BuildSection(
                $"Staged Changes ({staged.Count})",
                UiColorToken.SyntaxString,
                new UiButton("Unstage All", () => RunGitActionAsync(["reset", "HEAD"], "Unstaged all changes."), UiButtonVariant.Ghost, FontSize: 10.5, Padding: UiThickness.Symmetric(6, 2)),
                staged.Select(e => BuildFileRow(root, e.Code[..1], e.File, isStaged: true, isUntracked: false)).ToList()));
        }

        if (changes.Count > 0)
        {
            sections.Add(BuildSection(
                $"Changes ({changes.Count})",
                UiColorToken.DiagnosticWarning,
                new UiButton("Stage All", () => RunGitActionAsync(["add", "-u"], "Staged tracked changes."), UiButtonVariant.Ghost, FontSize: 10.5, Padding: UiThickness.Symmetric(6, 2)),
                changes.Select(e => BuildFileRow(root, e.Code[1..2], e.File, isStaged: false, isUntracked: false)).ToList()));
        }

        if (untracked.Count > 0)
        {
            sections.Add(BuildSection(
                $"Untracked Files ({untracked.Count})",
                UiColorToken.DiagnosticInfo,
                new UiButton("Add All", () => RunGitActionAsync(["add", "-A"], "Added all untracked files."), UiButtonVariant.Ghost, FontSize: 10.5, Padding: UiThickness.Symmetric(6, 2)),
                untracked.Select(e => BuildFileRow(root, "U", e.File, isStaged: false, isUntracked: true)).ToList()));
        }

        if (sections.Count == 0)
        {
            sections.Add(new UiEmptyState("Working tree clean."));
        }

        if (branchesCode == 0 && !string.IsNullOrWhiteSpace(branchesOut))
        {
            var branches = ParseBranches(branchesOut);
            if (branches.Count > 0)
            {
                sections.Add(new UiSeparator());
                sections.Add(BuildBranchesSection(branches));
            }
        }

        if (logCode == 0 && !string.IsNullOrWhiteSpace(logOut))
        {
            var commits = ParseLog(logOut);
            if (commits.Count > 0)
            {
                sections.Add(new UiSeparator());
                sections.Add(BuildCommitsSection(commits));
            }
        }

        _panelHandle?.SetText(BranchKey, branchLabel);
        _panelHandle?.SetText(SummaryKey, entries.Count == 0 ? "clean" : $"{entries.Count} changed");
        _panelHandle?.ReplaceChildren(ContentListKey, sections);
        _panelHandle?.SetText(
            StatusKey,
            entries.Count == 0 ? "Working tree clean." : $"{staged.Count} staged, {changes.Count} modified, {untracked.Count} untracked");
    }

    public async Task ShowDiffAsync(string filePath, bool staged = false, CancellationToken cancellationToken = default)
    {
        var root = _rootPath;
        if (string.IsNullOrWhiteSpace(root) || string.IsNullOrWhiteSpace(filePath))
        {
            return;
        }

        var args = staged
            ? new[] { "diff", "--cached", "--no-color", "--", filePath }
            : new[] { "diff", "--no-color", "--", filePath };
        var (code, output) = await RunGitAsync(args, root, cancellationToken).ConfigureAwait(false);
        if (code != 0)
        {
            await _ui.ShowMessageAsync("Git Diff Error", output.Trim(), cancellationToken).ConfigureAwait(false);
            return;
        }

        if (string.IsNullOrWhiteSpace(output))
        {
            _ui.SetStatusMessage($"No {(staged ? "staged " : "")}diff for {Path.GetFileName(filePath)}.");
            return;
        }

        var suffix = staged ? " (Staged)" : string.Empty;
        await _ui.OpenTextDocumentAsync($"{Path.GetFileName(filePath)}{suffix}.diff", output, "diff", cancellationToken).ConfigureAwait(false);
    }

    public async Task ShowBlameAsync(string filePath, CancellationToken cancellationToken = default)
    {
        var root = _rootPath;
        if (string.IsNullOrWhiteSpace(root) || string.IsNullOrWhiteSpace(filePath))
        {
            return;
        }

        var (code, output) = await RunGitAsync(["blame", "--", filePath], root, cancellationToken).ConfigureAwait(false);
        if (code != 0)
        {
            await _ui.ShowMessageAsync("Git Blame Error", output.Trim(), cancellationToken).ConfigureAwait(false);
            return;
        }

        await _ui.OpenTextDocumentAsync($"{Path.GetFileName(filePath)}.blame", output, null, cancellationToken).ConfigureAwait(false);
    }

    public async Task ShowCommitChangesAsync(string commitHash, CancellationToken cancellationToken = default)
    {
        var root = _rootPath;
        if (string.IsNullOrWhiteSpace(root) || string.IsNullOrWhiteSpace(commitHash))
        {
            return;
        }

        var (code, output) = await RunGitAsync(
            ["show", "--stat", "--patch", "--no-color", commitHash],
            root,
            cancellationToken).ConfigureAwait(false);
        if (code != 0)
        {
            await _ui.ShowMessageAsync("Git Commit Error", output.Trim(), cancellationToken).ConfigureAwait(false);
            return;
        }

        if (string.IsNullOrWhiteSpace(output))
        {
            _ui.SetStatusMessage($"No changes found in commit {commitHash}.");
            return;
        }

        await _ui.OpenTextDocumentAsync($"commit-{commitHash}.diff", output, "diff", cancellationToken).ConfigureAwait(false);
    }

    public async Task RevertFileAsync(string filePath, CancellationToken cancellationToken = default)
    {
        var name = Path.GetFileName(filePath);
        var confirmed = await _ui.ShowConfirmAsync(
            "Revert Changes",
            $"Discard all unstaged changes in '{name}'?\nThis cannot be undone.",
            confirmLabel: "Revert",
            cancelLabel: "Cancel",
            cancellationToken: cancellationToken).ConfigureAwait(false);
        if (!confirmed)
        {
            return;
        }

        await RunGitActionAsync(["checkout", "--", filePath], $"Reverted {name}.", cancellationToken).ConfigureAwait(false);
    }

    public async Task CommitAsync(CancellationToken cancellationToken = default)
    {
        var msg = _commitMessage.Trim();
        if (string.IsNullOrWhiteSpace(msg))
        {
            _panelHandle?.SetText(StatusKey, "Enter a commit message first.");
            return;
        }

        await RunGitActionAsync(["commit", "-m", msg], "Committed changes.", cancellationToken).ConfigureAwait(false);
        _commitMessage = string.Empty;
        _panelHandle?.SetText(CommitInputKey, string.Empty);
    }

    public async Task CreateBranchAsync(CancellationToken cancellationToken = default)
    {
        if (!_isGitRepo || string.IsNullOrWhiteSpace(_rootPath))
        {
            return;
        }

        var name = await _ui.ShowPromptAsync(
            "Create Branch",
            "Enter a name for the new branch:",
            placeholder: "feature/my-branch",
            confirmLabel: "Create",
            cancelLabel: "Cancel",
            cancellationToken: cancellationToken).ConfigureAwait(false);
        name = name?.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        await RunGitActionAsync(["checkout", "-b", name], $"Created and switched to '{name}'.", cancellationToken).ConfigureAwait(false);
    }

    public async Task CheckoutBranchAsync(GitBranchInfo branch, CancellationToken cancellationToken = default)
    {
        if (branch.IsCurrent)
        {
            return;
        }

        if (branch.IsRemote)
        {
            await RunGitActionAsync(["checkout", "--track", branch.Name], $"Tracking '{branch.Name}'.", cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await RunGitActionAsync(["checkout", branch.Name], $"Switched to '{branch.Name}'.", cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task RenameBranchAsync(string currentName, CancellationToken cancellationToken = default)
    {
        var newName = await _ui.ShowPromptAsync(
            "Rename Branch",
            $"Enter a new name for branch '{currentName}':",
            defaultValue: currentName,
            confirmLabel: "Rename",
            cancelLabel: "Cancel",
            cancellationToken: cancellationToken).ConfigureAwait(false);
        newName = newName?.Trim();
        if (string.IsNullOrWhiteSpace(newName) || string.Equals(newName, currentName, StringComparison.Ordinal))
        {
            return;
        }

        await RunGitActionAsync(["branch", "-m", currentName, newName], $"Renamed '{currentName}' to '{newName}'.", cancellationToken).ConfigureAwait(false);
    }

    public async Task DeleteBranchAsync(string branchName, CancellationToken cancellationToken = default)
    {
        var confirmed = await _ui.ShowConfirmAsync(
            "Delete Branch",
            $"Delete local branch '{branchName}'?",
            confirmLabel: "Delete",
            cancelLabel: "Cancel",
            cancellationToken: cancellationToken).ConfigureAwait(false);
        if (!confirmed)
        {
            return;
        }

        await RunGitActionAsync(["branch", "-d", branchName], $"Deleted branch '{branchName}'.", cancellationToken).ConfigureAwait(false);
    }

    public async Task MergeBranchAsync(string branchName, CancellationToken cancellationToken = default)
    {
        var confirmed = await _ui.ShowConfirmAsync(
            "Merge Branch",
            $"Merge '{branchName}' into the current branch?",
            confirmLabel: "Merge",
            cancelLabel: "Cancel",
            cancellationToken: cancellationToken).ConfigureAwait(false);
        if (!confirmed)
        {
            return;
        }

        await RunGitActionAsync(["merge", branchName], $"Merged '{branchName}'.", cancellationToken).ConfigureAwait(false);
    }

    public async Task RunGitActionAsync(IEnumerable<string> args, string successMsg, CancellationToken cancellationToken = default)
    {
        var root = _rootPath;
        if (string.IsNullOrWhiteSpace(root))
        {
            return;
        }

        var (code, output) = await RunGitAsync(args, root, cancellationToken).ConfigureAwait(false);
        var msg = code == 0 ? successMsg : $"Git error: {output.Trim()}";
        _panelHandle?.SetText(StatusKey, msg);
        _ui.SetStatusMessage(msg);
        await RefreshAsync(cancellationToken).ConfigureAwait(false);
    }

    public static IReadOnlyList<(string Code, string File)> ParseStatus(string output)
    {
        var list = new List<(string, string)>();
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.Length > 3)
            {
                list.Add((line[..2], line[3..].Trim()));
            }
        }

        return list;
    }

    public static IReadOnlyList<(string Hash, string Subject, string Author)> ParseLog(string output)
    {
        var list = new List<(string, string, string)>();
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            var parts = line.Split('\t');
            if (parts.Length >= 3)
            {
                list.Add((parts[0], parts[1], parts[2]));
            }
        }

        return list;
    }

    public static IReadOnlyList<GitBranchInfo> ParseBranches(string output)
    {
        var list = new List<GitBranchInfo>();
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            var parts = line.Split('\t');
            if (parts.Length < 2)
            {
                continue;
            }

            var isCurrent = parts[0].Trim() == "*";
            var name = parts[1].Trim();
            var hash = parts.Length >= 3 ? parts[2].Trim() : string.Empty;

            if (string.IsNullOrEmpty(name) || name.EndsWith("/HEAD", StringComparison.Ordinal))
            {
                continue;
            }

            var isRemote = name.StartsWith("remotes/", StringComparison.Ordinal) ||
                           name.Contains("origin/", StringComparison.Ordinal);
            if (name.StartsWith("remotes/", StringComparison.Ordinal))
            {
                name = name["remotes/".Length..];
            }

            list.Add(new GitBranchInfo(name, hash, isCurrent, isRemote));
        }

        return list
            .OrderByDescending(b => b.IsCurrent)
            .ThenBy(b => b.IsRemote)
            .ThenBy(b => b.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private void RegisterContextMenuItems()
    {
        _ui.RegisterContextMenuItem(new UiContextMenuItemRegistration(
            CtxAddId,
            "Add to VCS",
            ctx => RunGitActionAsync(["add", "--", ctx.FullPath], $"Added {Path.GetFileName(ctx.FullPath)} to Git."),
            Group: "Git",
            IsVisible: ctx => _isGitRepo && IsUntracked(ctx.FullPath)));

        _ui.RegisterContextMenuItem(new UiContextMenuItemRegistration(
            CtxDiffId,
            "Show Diff",
            ctx => ShowDiffAsync(ctx.FullPath, staged: IsStagedOnly(ctx.FullPath)),
            Group: "Git",
            IsVisible: ctx => _isGitRepo && !ctx.IsDirectory && !IsUntracked(ctx.FullPath)));

        _ui.RegisterContextMenuItem(new UiContextMenuItemRegistration(
            CtxStageId,
            "Stage File",
            ctx => RunGitActionAsync(["add", "--", ctx.FullPath], $"Staged {Path.GetFileName(ctx.FullPath)}."),
            Group: "Git",
            IsVisible: ctx => _isGitRepo && HasUnstagedChange(ctx.FullPath)));

        _ui.RegisterContextMenuItem(new UiContextMenuItemRegistration(
            CtxUnstageId,
            "Unstage File",
            ctx => RunGitActionAsync(["reset", "HEAD", "--", ctx.FullPath], $"Unstaged {Path.GetFileName(ctx.FullPath)}."),
            Group: "Git",
            IsVisible: ctx => _isGitRepo && IsStaged(ctx.FullPath)));

        _ui.RegisterContextMenuItem(new UiContextMenuItemRegistration(
            CtxRevertId,
            "Revert Changes…",
            ctx => RevertFileAsync(ctx.FullPath),
            Group: "Git",
            IsVisible: ctx => _isGitRepo && !ctx.IsDirectory && HasUnstagedChange(ctx.FullPath)));

        _ui.RegisterContextMenuItem(new UiContextMenuItemRegistration(
            CtxBlameId,
            "Show Blame",
            ctx => ShowBlameAsync(ctx.FullPath),
            Group: "Git",
            IsVisible: ctx => _isGitRepo && !ctx.IsDirectory && !IsUntracked(ctx.FullPath)));

        _ui.RegisterContextMenuItem(new UiContextMenuItemRegistration(
            CtxCopyRelId,
            "Copy Path Relative to Repo",
            async ctx =>
            {
                var rel = GetRelativePath(ctx.FullPath);
                if (!string.IsNullOrEmpty(rel))
                {
                    await _ui.SetClipboardTextAsync(rel).ConfigureAwait(false);
                    _ui.SetStatusMessage($"Copied '{rel}' to clipboard.");
                }
            },
            Group: "Git",
            IsVisible: _ => _isGitRepo));
    }

    private UiElement BuildSection(
        string title,
        UiColorToken accentColor,
        UiElement actionButton,
        IReadOnlyList<UiElement> rows)
    {
        var header = new UiGrid(
            ["*", "Auto"],
            ["Auto"],
            [
                new UiGridChild(new UiText(title, FontSize: 11, Bold: true, Color: accentColor, TrimEllipsis: true), Column: 0),
                new UiGridChild(actionButton, Column: 1)
            ],
            Margin: new UiThickness(2, 4, 2, 2));

        var items = new List<UiElement>(rows.Count + 1) { header };
        items.AddRange(rows);
        return new UiStack(items, Spacing: 2);
    }

    private UiElement BuildFileRow(string root, string badgeCode, string relPath, bool isStaged, bool isUntracked)
    {
        var fullPath = Path.Combine(root, relPath);
        var fileName = Path.GetFileName(relPath.TrimEnd('/', '\\'));
        var dir = Path.GetDirectoryName(relPath.TrimEnd('/', '\\'))?.Replace('\\', '/');
        var label = string.IsNullOrEmpty(dir) ? fileName : $"{fileName}  ·  {dir}";

        var badgeColor = isUntracked
            ? UiColorToken.DiagnosticInfo
            : isStaged
                ? UiColorToken.SyntaxString
                : badgeCode == "D"
                    ? UiColorToken.DiagnosticError
                    : UiColorToken.DiagnosticWarning;

        var actions = new List<UiElement>();
        if (!isUntracked)
        {
            actions.Add(new UiButton(
                "Diff",
                () => ShowDiffAsync(fullPath, staged: isStaged),
                UiButtonVariant.Ghost,
                FontSize: 10.5,
                Padding: UiThickness.Symmetric(5, 2),
                Tooltip: "Show diff"));
        }

        actions.Add(new UiButton(
            isStaged ? "−" : "+",
            async () =>
            {
                if (isStaged)
                {
                    await RunGitActionAsync(["reset", "HEAD", "--", fullPath], $"Unstaged {fileName}.").ConfigureAwait(false);
                }
                else
                {
                    await RunGitActionAsync(["add", "--", fullPath], $"Staged {fileName}.").ConfigureAwait(false);
                }
            },
            UiButtonVariant.Ghost,
            FontSize: 12,
            Padding: UiThickness.Symmetric(6, 2),
            Tooltip: isStaged ? "Unstage file" : (isUntracked ? "Add to VCS" : "Stage file")));

        if (!isStaged && !isUntracked)
        {
            actions.Add(new UiButton(
                "↩",
                () => RevertFileAsync(fullPath),
                UiButtonVariant.Ghost,
                FontSize: 11,
                Padding: UiThickness.Symmetric(5, 2),
                Tooltip: "Revert changes"));
        }

        return new UiGrid(
            ["Auto", "*", "Auto"],
            ["Auto"],
            [
                new UiGridChild(new UiBadge(badgeCode, badgeColor, Width: 20, FontSize: 10.5), Column: 0),
                new UiGridChild(
                    new UiButton(
                        label,
                        () => _ui.OpenFileAsync(fullPath),
                        UiButtonVariant.Ghost,
                        FontSize: 11.5,
                        Padding: UiThickness.Symmetric(4, 2),
                        HorizontalContentAlignment: UiAlignment.Start,
                        TrimEllipsis: true,
                        Tooltip: relPath),
                    Column: 1),
                new UiGridChild(
                    new UiStack(actions, Orientation: UiOrientation.Horizontal, Spacing: 1),
                    Column: 2)
            ]);
    }

    private UiElement BuildBranchesSection(IReadOnlyList<GitBranchInfo> branches)
    {
        var header = new UiGrid(
            ["*", "Auto"],
            ["Auto"],
            [
                new UiGridChild(new UiText($"Branches ({branches.Count})", FontSize: 11, Bold: true, Color: UiColorToken.SyntaxType, TrimEllipsis: true), Column: 0),
                new UiGridChild(
                    new UiButton("+ New Branch", () => CreateBranchAsync(), UiButtonVariant.Ghost, FontSize: 10.5, Padding: UiThickness.Symmetric(6, 2), Tooltip: "Create and checkout a new branch"),
                    Column: 1)
            ],
            Margin: new UiThickness(2, 2, 2, 2));

        var items = new List<UiElement>(branches.Count + 1) { header };
        foreach (var branch in branches)
        {
            var actions = new List<UiElement>();
            if (!branch.IsCurrent)
            {
                actions.Add(new UiButton(
                    "Checkout",
                    () => CheckoutBranchAsync(branch),
                    UiButtonVariant.Ghost,
                    FontSize: 10.5,
                    Padding: UiThickness.Symmetric(5, 2),
                    Tooltip: $"Checkout '{branch.Name}'"));

                if (!branch.IsRemote)
                {
                    actions.Add(new UiButton(
                        "Merge",
                        () => MergeBranchAsync(branch.Name),
                        UiButtonVariant.Ghost,
                        FontSize: 10.5,
                        Padding: UiThickness.Symmetric(5, 2),
                        Tooltip: $"Merge '{branch.Name}' into current branch"));
                }
            }

            if (!branch.IsRemote)
            {
                actions.Add(new UiButton(
                    "Rename",
                    () => RenameBranchAsync(branch.Name),
                    UiButtonVariant.Ghost,
                    FontSize: 10.5,
                    Padding: UiThickness.Symmetric(5, 2),
                    Tooltip: $"Rename '{branch.Name}'"));
            }

            if (!branch.IsCurrent && !branch.IsRemote)
            {
                actions.Add(new UiButton(
                    "Del",
                    () => DeleteBranchAsync(branch.Name),
                    UiButtonVariant.Ghost,
                    FontSize: 10.5,
                    Padding: UiThickness.Symmetric(5, 2),
                    Tooltip: $"Delete '{branch.Name}'"));
            }

            var badgeText = branch.IsCurrent ? "●" : (branch.IsRemote ? "R" : "○");
            var badgeColor = branch.IsCurrent
                ? UiColorToken.SyntaxString
                : (branch.IsRemote ? UiColorToken.Muted : UiColorToken.SyntaxType);

            items.Add(new UiGrid(
                ["Auto", "*", "Auto"],
                ["Auto"],
                [
                    new UiGridChild(new UiBadge(badgeText, badgeColor, Width: 18, FontSize: 10.5), Column: 0),
                    new UiGridChild(
                        new UiText(
                            branch.Name,
                            FontSize: 11.5,
                            Bold: branch.IsCurrent,
                            Muted: branch.IsRemote,
                            TrimEllipsis: true),
                        Column: 1),
                    new UiGridChild(
                        new UiStack(actions, Orientation: UiOrientation.Horizontal, Spacing: 1),
                        Column: 2)
                ],
                Margin: new UiThickness(2, 1, 2, 1)));
        }

        return new UiStack(items, Spacing: 2);
    }

    private UiElement BuildCommitsSection(IReadOnlyList<(string Hash, string Subject, string Author)> commits)
    {
        var items = new List<UiElement>(commits.Count + 1)
        {
            new UiText("Recent Commits", FontSize: 11, Bold: true, Muted: true, Margin: new UiThickness(2, 2, 2, 2))
        };

        foreach (var (hash, subject, author) in commits)
        {
            items.Add(new UiGrid(
                ["Auto", "*", "Auto", "Auto"],
                ["Auto"],
                [
                    new UiGridChild(new UiBadge(hash, UiColorToken.SyntaxType, Width: 60, FontSize: 10.5), Column: 0),
                    new UiGridChild(
                        new UiButton(
                            subject,
                            () => ShowCommitChangesAsync(hash),
                            UiButtonVariant.Ghost,
                            FontSize: 11.5,
                            Padding: UiThickness.Symmetric(4, 2),
                            HorizontalContentAlignment: UiAlignment.Start,
                            TrimEllipsis: true,
                            Tooltip: $"{hash} — {subject} ({author})"),
                        Column: 1),
                    new UiGridChild(new UiText(author, FontSize: 10.5, Muted: true, Margin: new UiThickness(6, 0, 4, 0)), Column: 2),
                    new UiGridChild(
                        new UiButton(
                            "Diff",
                            () => ShowCommitChangesAsync(hash),
                            UiButtonVariant.Ghost,
                            FontSize: 10.5,
                            Padding: UiThickness.Symmetric(5, 2),
                            Tooltip: $"View changes in commit {hash}"),
                        Column: 3)
                ],
                Margin: new UiThickness(2, 1, 2, 1)));
        }

        return new UiStack(items, Spacing: 2);
    }

    private void OnWorkspaceOpened(object? sender, string rootPath) => SetRootPath(rootPath);

    private void OnWorkspaceClosed(object? sender, EventArgs e) => SetRootPath(null);

    private void OnWorkspaceFilesChanged(object? sender, WorkspaceFilesChangedEventArgs e)
    {
        if (!_isGitRepo || string.IsNullOrWhiteSpace(_rootPath))
        {
            return;
        }

        // React strictly to .gitignore / exclude changes by clearing cached prompt state and refreshing.
        var gitIgnoreChanged = e.Changes.Any(c =>
            IsGitIgnoreFile(c.FullPath) ||
            (c.OldFullPath is not null && IsGitIgnoreFile(c.OldFullPath)));
        if (gitIgnoreChanged)
        {
            _promptedNewFiles.Clear();
        }

        var createdFiles = e.Changes
            .Where(c => c.Kind == WorkspaceFileChangeKind.Created)
            .Select(c => c.FullPath)
            .Where(p => !string.IsNullOrWhiteSpace(p) && File.Exists(p) && !IsInsideGitDirectory(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (createdFiles.Count > 0)
        {
            _ = PromptAddNewFilesAsync(createdFiles);
        }

        _ = RefreshAsync();
    }

    public static bool IsGitIgnoreFile(string path)
    {
        var fileName = Path.GetFileName(path);
        if (string.Equals(fileName, ".gitignore", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var normalized = path.Replace('\\', '/');
        return normalized.EndsWith("/.git/info/exclude", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsInsideGitDirectory(string fullPath)
    {
        var parts = fullPath.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        return parts.Any(p => string.Equals(p, ".git", StringComparison.OrdinalIgnoreCase));
    }

    public static async Task<bool> IsIgnoredByGitAsync(
        string repoRoot,
        string fullPath,
        CancellationToken cancellationToken = default)
    {
        if (IsInsideGitDirectory(fullPath))
        {
            return true;
        }

        // git check-ignore exits 0 when ignored, 1 when not ignored, other codes on error.
        var (exitCode, _) = await RunGitAsync(["check-ignore", "-q", "--", fullPath], repoRoot, cancellationToken).ConfigureAwait(false);
        return exitCode != 1;
    }

    private async Task PromptAddNewFilesAsync(IReadOnlyList<string> filePaths)
    {
        var root = _rootPath;
        if (string.IsNullOrWhiteSpace(root))
        {
            return;
        }

        await _promptGate.WaitAsync().ConfigureAwait(false);
        try
        {
            foreach (var fullPath in filePaths)
            {
                if (!_promptedNewFiles.TryAdd(fullPath, 0))
                {
                    continue;
                }

                if (await IsIgnoredByGitAsync(root, fullPath, CancellationToken.None).ConfigureAwait(false))
                {
                    continue;
                }

                var (trackedCode, _) = await RunGitAsync(["ls-files", "--error-unmatch", "--", fullPath], root, CancellationToken.None).ConfigureAwait(false);
                if (trackedCode == 0)
                {
                    continue;
                }

                var rel = GetRelativePath(fullPath);
                var add = await _ui.ShowConfirmAsync(
                    "Add File to Git?",
                    $"Do you want to add '{rel}' to Git version control?",
                    confirmLabel: "Add to VCS",
                    cancelLabel: "Skip").ConfigureAwait(false);
                if (add)
                {
                    await RunGitActionAsync(["add", "--", fullPath], $"Added {rel} to Git.").ConfigureAwait(false);
                }
            }
        }
        finally
        {
            _promptGate.Release();
        }
    }

    private bool IsUntracked(string fullPath)
    {
        var rel = NormalizeRelPath(GetRelativePath(fullPath));
        return _statusByRelPath.TryGetValue(rel, out var code) && code == "??";
    }

    private bool IsStaged(string fullPath)
    {
        var rel = NormalizeRelPath(GetRelativePath(fullPath));
        return _statusByRelPath.TryGetValue(rel, out var code) && code.Length >= 1 && code[0] is not ' ' and not '?';
    }

    private bool IsStagedOnly(string fullPath)
    {
        var rel = NormalizeRelPath(GetRelativePath(fullPath));
        return _statusByRelPath.TryGetValue(rel, out var code) && code.Length >= 2 && code[0] is not ' ' and not '?' && code[1] == ' ';
    }

    private bool HasUnstagedChange(string fullPath)
    {
        var rel = NormalizeRelPath(GetRelativePath(fullPath));
        return _statusByRelPath.TryGetValue(rel, out var code) && code.Length >= 2 && code[1] is not ' ' and not '?';
    }

    private string GetRelativePath(string fullPath)
    {
        if (string.IsNullOrWhiteSpace(_rootPath))
        {
            return fullPath;
        }

        try
        {
            return Path.GetRelativePath(_rootPath, fullPath);
        }
        catch
        {
            return fullPath;
        }
    }

    private static string NormalizeRelPath(string path) =>
        path.Replace('\\', '/').TrimStart('.', '/').TrimEnd('/');

    private static async Task<(int ExitCode, string Output)> RunGitAsync(
        IEnumerable<string> args,
        string workingDir,
        CancellationToken cancellationToken)
    {
        try
        {
            using var p = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = "git",
                    WorkingDirectory = workingDir,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                }
            };
            foreach (var a in args)
            {
                p.StartInfo.ArgumentList.Add(a);
            }

            p.Start();
            var stdout = await p.StandardOutput.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
            var stderr = await p.StandardError.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
            await p.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            return (p.ExitCode, p.ExitCode == 0 ? stdout : (string.IsNullOrWhiteSpace(stderr) ? stdout : stderr));
        }
        catch (Exception ex)
        {
            return (-1, ex.Message);
        }
    }
}
