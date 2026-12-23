using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace NetStar.Avalonia.Controls;

/// <summary>
/// Dockable shadcn-styled Git tool window displaying changed files, branch indicator,
/// stage/unstage toggles, commit message box, and pull/push actions.
/// </summary>
public sealed class GitToolPanel : UserControl
{
    private readonly TextBlock _branchText = new() { FontSize = 11.5, FontWeight = FontWeight.SemiBold, Text = "No repo" };
    private readonly TextBox _commitBox = new() { Classes = { "shadcn" }, Watermark = "Commit message..." };
    private readonly StackPanel _filesList = new() { Spacing = 4 };
    private readonly TextBlock _statusText = new() { FontSize = 11.5, Classes = { "muted" }, Text = "Open a Git repository." };
    private string? _rootPath;

    public GitToolPanel()
    {
        var refreshBtn = CreateBtn("Refresh", "secondary", async () => await RefreshAsync());
        var stageAllBtn = CreateBtn("Stage All", "secondary", async () => await RunGitActionAsync(["add", "-A"], "Staged all changes."));
        var pullBtn = CreateBtn("Pull", "ghost", async () => await RunGitActionAsync(["pull"], "Pull completed."));
        var pushBtn = CreateBtn("Push", "ghost", async () => await RunGitActionAsync(["push"], "Push completed."));
        var commitBtn = CreateBtn("Commit", "primary", async () => await CommitAsync());

        var topBar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Children = { _branchText, refreshBtn, stageAllBtn, pullBtn, pushBtn }
        };

        var commitRow = new Grid { ColumnDefinitions = ColumnDefinitions.Parse("*,Auto"), Margin = new Thickness(0, 6, 0, 0) };
        Grid.SetColumn(_commitBox, 0);
        Grid.SetColumn(commitBtn, 1);
        commitBtn.Margin = new Thickness(6, 0, 0, 0);
        commitRow.Children.Add(_commitBox);
        commitRow.Children.Add(commitBtn);

        var header = new Border
        {
            Padding = new Thickness(10, 8),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = new StackPanel { Children = { topBar, commitRow } }
        };
        header.Bind(Border.BorderBrushProperty, header.GetResourceObservable("Theme.Border"));

        var scroll = new ScrollViewer { Padding = new Thickness(10), Content = _filesList };
        var footer = new Border
        {
            Padding = new Thickness(10, 5),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Child = _statusText
        };
        footer.Bind(Border.BorderBrushProperty, footer.GetResourceObservable("Theme.Border"));

        var root = new Grid { RowDefinitions = RowDefinitions.Parse("Auto,*,Auto") };
        Grid.SetRow(header, 0);
        Grid.SetRow(scroll, 1);
        Grid.SetRow(footer, 2);
        root.Children.Add(header);
        root.Children.Add(scroll);
        root.Children.Add(footer);
        Content = root;
    }

    public void SetRootPath(string? path)
    {
        _rootPath = path;
        _ = RefreshAsync();
    }

    public async Task RefreshAsync()
    {
        if (string.IsNullOrWhiteSpace(_rootPath) || !Directory.Exists(_rootPath))
        {
            return;
        }

        var (branchCode, branchOut) = await RunGitAsync(["rev-parse", "--abbrev-ref", "HEAD"], _rootPath);
        var (statusCode, statusOut) = await RunGitAsync(["status", "--porcelain"], _rootPath);

        Dispatcher.UIThread.Post(() =>
        {
            _branchText.Text = branchCode == 0 ? $"⎇ {branchOut.Trim()}" : "No repo";
            _filesList.Children.Clear();
            if (statusCode != 0)
            {
                _statusText.Text = "Not a Git repository.";
                return;
            }

            var entries = ParseStatus(statusOut);
            foreach (var (code, file) in entries)
            {
                var isStaged = code.Length >= 1 && code[0] is not ' ' and not '?';
                var toggleBtn = CreateBtn(isStaged ? "Unstage" : "Stage", "ghost", async () =>
                {
                    if (isStaged) await RunGitActionAsync(["reset", "HEAD", "--", file], $"Unstaged {file}.");
                    else await RunGitActionAsync(["add", "--", file], $"Staged {file}.");
                });
                toggleBtn.FontSize = 11;
                toggleBtn.Padding = new Thickness(6, 2);

                var row = new Grid { ColumnDefinitions = ColumnDefinitions.Parse("Auto,*,Auto") };
                var badge = new TextBlock
                {
                    Text = code.Trim(),
                    FontSize = 11,
                    FontWeight = FontWeight.SemiBold,
                    Width = 26,
                    VerticalAlignment = VerticalAlignment.Center
                };
                badge.Bind(TextBlock.ForegroundProperty, badge.GetResourceObservable(isStaged ? "Token.Syntax.String" : "Token.Diagnostic.Warning"));
                var label = new TextBlock { Text = file, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
                Grid.SetColumn(badge, 0);
                Grid.SetColumn(label, 1);
                Grid.SetColumn(toggleBtn, 2);
                row.Children.Add(badge);
                row.Children.Add(label);
                row.Children.Add(toggleBtn);
                _filesList.Children.Add(row);
            }

            _statusText.Text = entries.Count == 0 ? "Working tree clean." : $"{entries.Count} changed file(s).";
        });
    }

    private async Task CommitAsync()
    {
        var msg = _commitBox.Text?.Trim();
        if (string.IsNullOrWhiteSpace(msg))
        {
            _statusText.Text = "Enter a commit message first.";
            return;
        }

        await RunGitActionAsync(["commit", "-m", msg], "Committed changes.");
        _commitBox.Text = string.Empty;
    }

    private async Task RunGitActionAsync(IEnumerable<string> args, string successMsg)
    {
        if (string.IsNullOrWhiteSpace(_rootPath))
        {
            return;
        }

        var (code, output) = await RunGitAsync(args, _rootPath);
        _statusText.Text = code == 0 ? successMsg : $"Git error: {output.Trim()}";
        await RefreshAsync();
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

    private static Button CreateBtn(string text, string styleClass, Func<Task> onClick)
    {
        var btn = new Button
        {
            Classes = { styleClass },
            Content = text,
            Padding = new Thickness(10, 4),
            VerticalContentAlignment = VerticalAlignment.Center
        };
        btn.Click += async (_, _) => await onClick();
        return btn;
    }

    private static async Task<(int ExitCode, string Output)> RunGitAsync(IEnumerable<string> args, string workingDir)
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
            foreach (var a in args) p.StartInfo.ArgumentList.Add(a);
            p.Start();
            var stdout = await p.StandardOutput.ReadToEndAsync().ConfigureAwait(false);
            var stderr = await p.StandardError.ReadToEndAsync().ConfigureAwait(false);
            await p.WaitForExitAsync().ConfigureAwait(false);
            return (p.ExitCode, p.ExitCode == 0 ? stdout : (string.IsNullOrWhiteSpace(stderr) ? stdout : stderr));
        }
        catch (Exception ex)
        {
            return (-1, ex.Message);
        }
    }
}
