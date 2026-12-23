using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace NetStar.Avalonia.Controls;

/// <summary>
/// Minimal shadcn-styled Test Explorer panel running <c>dotnet test --list-tests</c> and <c>dotnet test</c>.
/// </summary>
public sealed class TestExplorerPanel : UserControl
{
    private readonly StackPanel _testsList = new() { Spacing = 4 };
    private readonly TextBlock _statusText = new() { FontSize = 11.5, Classes = { "muted" }, Text = "Click Discover to list tests." };
    private readonly Dictionary<string, TextBlock> _statusIcons = new(StringComparer.Ordinal);
    private string? _solutionRoot;
    private CancellationTokenSource? _cts;

    public event EventHandler<string>? DebugTestRequested;

    public TestExplorerPanel()
    {
        var discoverBtn = new Button
        {
            Classes = { "secondary" },
            Content = "Discover",
            Padding = new Thickness(10, 4),
            FontSize = 11.5,
            VerticalContentAlignment = VerticalAlignment.Center
        };
        discoverBtn.Click += async (_, _) => await DiscoverTestsAsync();

        var runAllBtn = new Button
        {
            Classes = { "primary" },
            Content = "Run All",
            Padding = new Thickness(10, 4),
            FontSize = 11.5,
            VerticalContentAlignment = VerticalAlignment.Center
        };
        runAllBtn.Click += async (_, _) => await RunTestsAsync(filter: null);

        var toolbar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Children = { discoverBtn, runAllBtn }
        };

        var header = new Border
        {
            Padding = new Thickness(10, 6),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = new DockPanel
            {
                LastChildFill = true,
                Children =
                {
                    toolbar,
                    new TextBlock
                    {
                        Text = "TEST EXPLORER",
                        FontSize = 11,
                        FontWeight = FontWeight.SemiBold,
                        Margin = new Thickness(10, 0, 0, 0),
                        VerticalAlignment = VerticalAlignment.Center
                    }
                }
            }
        };
        header.Bind(Border.BorderBrushProperty, header.GetResourceObservable("Theme.Border"));

        var statusBar = new Border
        {
            Padding = new Thickness(10, 5),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Child = _statusText
        };
        statusBar.Bind(Border.BorderBrushProperty, statusBar.GetResourceObservable("Theme.Border"));

        var scroll = new ScrollViewer
        {
            Padding = new Thickness(8),
            Content = _testsList
        };

        var root = new Grid { RowDefinitions = RowDefinitions.Parse("Auto,*,Auto") };
        Grid.SetRow(header, 0);
        Grid.SetRow(scroll, 1);
        Grid.SetRow(statusBar, 2);
        root.Children.Add(header);
        root.Children.Add(scroll);
        root.Children.Add(statusBar);
        Content = root;
    }

    public void SetSolutionRoot(string? root) => _solutionRoot = root;

    public async Task DiscoverTestsAsync()
    {
        if (string.IsNullOrWhiteSpace(_solutionRoot))
        {
            _statusText.Text = "No solution open.";
            return;
        }

        CancelPending();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;

        _statusText.Text = "Discovering tests...";
        _testsList.Children.Clear();

        try
        {
            var output = await RunDotNetAsync(["test", "--list-tests", "--no-build"], _solutionRoot, ct);
            var tests = ParseListedTests(output);
            Dispatcher.UIThread.Post(() =>
            {
                _testsList.Children.Clear();
                _statusIcons.Clear();
                foreach (var testName in tests)
                {
                    var icon = new TextBlock
                    {
                        Text = "○",
                        FontSize = 11,
                        Width = 16,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    icon.Bind(TextBlock.ForegroundProperty, icon.GetResourceObservable("Theme.MutedForeground"));
                    _statusIcons[testName] = icon;

                    var runBtn = new Button
                    {
                        Classes = { "ghost" },
                        Content = "▶",
                        Padding = new Thickness(6, 2),
                        FontSize = 11,
                        VerticalContentAlignment = VerticalAlignment.Center
                    };
                    ToolTip.SetTip(runBtn, "Run test");
                    var captured = testName;
                    runBtn.Click += async (_, _) => await RunTestsAsync(captured);

                    var debugBtn = new Button
                    {
                        Classes = { "ghost" },
                        Content = "🐞",
                        Padding = new Thickness(4, 2),
                        FontSize = 11,
                        VerticalContentAlignment = VerticalAlignment.Center
                    };
                    ToolTip.SetTip(debugBtn, "Debug test");
                    debugBtn.Click += (_, _) => DebugTestRequested?.Invoke(this, captured);

                    var label = new TextBlock
                    {
                        Text = testName,
                        FontSize = 11.5,
                        VerticalAlignment = VerticalAlignment.Center,
                        TextTrimming = TextTrimming.CharacterEllipsis
                    };

                    var row = new Grid { ColumnDefinitions = ColumnDefinitions.Parse("Auto,Auto,Auto,*") };
                    Grid.SetColumn(icon, 0);
                    Grid.SetColumn(runBtn, 1);
                    Grid.SetColumn(debugBtn, 2);
                    Grid.SetColumn(label, 3);
                    row.Children.Add(icon);
                    row.Children.Add(runBtn);
                    row.Children.Add(debugBtn);
                    row.Children.Add(label);
                    _testsList.Children.Add(row);
                }

                _statusText.Text = tests.Count == 0 ? "No tests found." : $"Discovered {tests.Count} test(s).";
            });
        }
        catch (Exception ex)
        {
            _statusText.Text = $"Discovery failed: {ex.Message}";
        }
    }

    public async Task RunTestsAsync(string? filter)
    {
        if (string.IsNullOrWhiteSpace(_solutionRoot))
        {
            _statusText.Text = "No solution open.";
            return;
        }

        CancelPending();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;

        _statusText.Text = filter is null ? "Running all tests..." : $"Running {filter}...";
        try
        {
            var args = new List<string> { "test", "--no-build", "--verbosity", "normal" };
            if (!string.IsNullOrWhiteSpace(filter))
            {
                args.Add("--filter");
                args.Add($"FullyQualifiedName~{filter}");
            }

            var output = await RunDotNetAsync(args, _solutionRoot, ct);
            var perTest = ParseTestOutcomes(output);
            Dispatcher.UIThread.Post(() =>
            {
                foreach (var (name, passed) in perTest)
                {
                    if (_statusIcons.TryGetValue(name, out var icon))
                    {
                        icon.Text = passed ? "✓" : "✗";
                        icon.Bind(TextBlock.ForegroundProperty,
                            icon.GetResourceObservable(passed ? "Token.Syntax.String" : "Token.Diagnostic.Error"));
                    }
                }
            });

            var summary = output.Split('\n')
                .LastOrDefault(l => l.Contains("Passed!", StringComparison.Ordinal) || l.Contains("Failed!", StringComparison.Ordinal))
                ?.Trim() ?? "Test run finished.";
            _statusText.Text = summary;
        }
        catch (Exception ex)
        {
            _statusText.Text = $"Test run failed: {ex.Message}";
        }
    }

    public static IReadOnlyList<(string TestName, bool Passed)> ParseTestOutcomes(string output)
    {
        var results = new List<(string, bool)>();
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("Passed ", StringComparison.Ordinal))
            {
                var name = line["Passed ".Length..].Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
                if (!string.IsNullOrEmpty(name)) results.Add((name, true));
            }
            else if (line.StartsWith("Failed ", StringComparison.Ordinal))
            {
                var name = line["Failed ".Length..].Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
                if (!string.IsNullOrEmpty(name)) results.Add((name, false));
            }
        }

        return results;
    }

    private static List<string> ParseListedTests(string output)
    {
        var list = new List<string>();
        var inList = false;
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.Contains("The following Tests are available:", StringComparison.OrdinalIgnoreCase))
            {
                inList = true;
                continue;
            }

            if (inList && line.StartsWith("    ", StringComparison.Ordinal))
            {
                var name = line.Trim();
                if (!string.IsNullOrWhiteSpace(name))
                {
                    list.Add(name);
                }
            }
        }

        return list;
    }

    private static async Task<string> RunDotNetAsync(IEnumerable<string> args, string workingDir, CancellationToken ct)
    {
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = "dotnet",
                WorkingDirectory = workingDir,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            }
        };

        foreach (var a in args)
        {
            process.StartInfo.ArgumentList.Add(a);
        }

        process.Start();
        var stdout = await process.StandardOutput.ReadToEndAsync(ct).ConfigureAwait(false);
        await process.WaitForExitAsync(ct).ConfigureAwait(false);
        return stdout;
    }

    private void CancelPending()
    {
        var old = Interlocked.Exchange(ref _cts, null);
        old?.Cancel();
        old?.Dispose();
    }
}
