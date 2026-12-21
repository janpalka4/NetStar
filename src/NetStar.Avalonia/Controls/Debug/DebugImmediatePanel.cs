using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using NetStar.Core.Debug;
using NetStar.Sdk;

namespace NetStar.Avalonia.Controls.Debug;

/// <summary>
/// Interactive Immediate Window (REPL) for evaluating C# expressions in the active stack frame.
/// </summary>
public sealed class DebugImmediatePanel : UserControl
{
    private readonly StackPanel _historyPanel = new() { Spacing = 3, Margin = new Thickness(8, 6) };
    private readonly ScrollViewer _scrollViewer = new();
    private readonly TextBox _input = new() { Watermark = "Evaluate expression (Enter, ↑/↓ history, 'clear')...", FontSize = 12, Height = 28 };
    private readonly List<string> _commandHistory = [];
    private int _historyIndex = -1;
    private DebugService? _debugService;

    public DebugImmediatePanel()
    {
        _scrollViewer.Content = _historyPanel;

        var inputBar = new Border
        {
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(6),
            Child = _input
        };
        inputBar.Bind(Border.BorderBrushProperty, inputBar.GetResourceObservable("Theme.Border"));

        _input.KeyDown += OnInputKeyDown;

        var root = new Grid { RowDefinitions = new RowDefinitions("*,Auto") };
        Grid.SetRow(_scrollViewer, 0);
        Grid.SetRow(inputBar, 1);
        root.Children.Add(_scrollViewer);
        root.Children.Add(inputBar);
        Content = root;
    }

    public void Initialize(DebugService debugService)
    {
        _debugService = debugService;
    }

    private async void OnInputKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Up)
        {
            if (_commandHistory.Count > 0)
            {
                _historyIndex = Math.Clamp(_historyIndex < 0 ? _commandHistory.Count - 1 : _historyIndex - 1, 0, _commandHistory.Count - 1);
                _input.Text = _commandHistory[_historyIndex];
                _input.CaretIndex = _input.Text.Length;
            }
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Down)
        {
            if (_commandHistory.Count > 0 && _historyIndex >= 0)
            {
                _historyIndex++;
                if (_historyIndex >= _commandHistory.Count)
                {
                    _historyIndex = -1;
                    _input.Text = string.Empty;
                }
                else
                {
                    _input.Text = _commandHistory[_historyIndex];
                    _input.CaretIndex = _input.Text.Length;
                }
            }
            e.Handled = true;
            return;
        }

        if (e.Key != Key.Enter)
        {
            return;
        }

        e.Handled = true;
        var text = _input.Text?.Trim();
        _input.Text = string.Empty;
        _historyIndex = -1;
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        if (string.Equals(text, "clear", StringComparison.OrdinalIgnoreCase))
        {
            _historyPanel.Children.Clear();
            return;
        }

        _commandHistory.Add(text);
        AppendLine($"> {text}", isMuted: true, isError: false);

        if (_debugService is null)
        {
            AppendLine("Debug service is not initialized.", isMuted: false, isError: true);
            return;
        }

        try
        {
            // Workaround for netcoredbg lacking SimpleAssignmentExpression in DAP evaluate:
            // intercept simple assignments (lhs = rhs) and apply them via SetVariableAsync.
            if (TryParseAssignment(text, out var targetExpr, out var valueExpr))
            {
                if (_debugService.State != DebugSessionState.Paused)
                {
                    AppendLine("Cannot assign value while debugger is not paused.", isMuted: false, isError: true);
                    return;
                }

                var assigned = await TryAssignVariableAsync(targetExpr, valueExpr);
                if (assigned is not null)
                {
                    var fmt = string.IsNullOrWhiteSpace(assigned.Type) ? assigned.Value : $"{assigned.Value}  ({assigned.Type})";
                    AppendLine(fmt, isMuted: false, isError: false);
                    return;
                }

                AppendLine($"Cannot assign '{targetExpr}': variable not found or assignment failed.", isMuted: false, isError: true);
                return;
            }

            var result = await _debugService.EvaluateAsync(text, DebugEvaluateContext.Repl);
            var formatted = string.IsNullOrWhiteSpace(result.Type) ? result.Result : $"{result.Result}  ({result.Type})";
            AppendLine(formatted, isMuted: false, isError: result.IsError);
        }
        catch (Exception ex)
        {
            AppendLine($"Error: {ex.Message}", isMuted: false, isError: true);
        }
    }

    private static bool TryParseAssignment(string input, out string target, out string value)
    {
        target = string.Empty;
        value = string.Empty;

        var eqIdx = -1;
        var inString = false;
        for (var i = 0; i < input.Length; i++)
        {
            var ch = input[i];
            if (ch == '"' && (i == 0 || input[i - 1] != '\\'))
            {
                inString = !inString;
                continue;
            }

            if (inString || ch != '=')
            {
                continue;
            }

            var prev = i > 0 ? input[i - 1] : '\0';
            var next = i + 1 < input.Length ? input[i + 1] : '\0';
            if (prev is '=' or '!' or '<' or '>' || next is '=' or '>')
            {
                i++;
                continue;
            }

            eqIdx = i;
            break;
        }

        if (eqIdx <= 0)
        {
            return false;
        }

        target = input[..eqIdx].Trim();
        value = input[(eqIdx + 1)..].Trim();
        return !string.IsNullOrEmpty(target) && !string.IsNullOrEmpty(value);
    }

    private async Task<DebugVariable?> TryAssignVariableAsync(string targetPath, string rawValueExpr)
    {
        if (_debugService is null || _debugService.State != DebugSessionState.Paused || _debugService.ActiveFrameId is not int frameId)
        {
            return null;
        }

        var segments = targetPath.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (segments.Length == 0)
        {
            return null;
        }

        // First locate the root variable's parent scope (or walk dotted members).
        var scopes = await _debugService.GetScopesAsync(frameId);
        int parentRef = 0;
        DebugVariable? currentVar = null;

        foreach (var scope in scopes.Where(s => !s.Expensive))
        {
            var vars = await _debugService.GetVariablesAsync(scope.VariablesReference);
            var match = vars.FirstOrDefault(v => string.Equals(v.Name, segments[0], StringComparison.Ordinal));
            if (match is not null)
            {
                parentRef = scope.VariablesReference;
                currentVar = match;
                break;
            }
        }

        if (currentVar is null)
        {
            return null;
        }

        for (var i = 1; i < segments.Length; i++)
        {
            if (currentVar.VariablesReference <= 0)
            {
                return null;
            }

            parentRef = currentVar.VariablesReference;
            var children = await _debugService.GetVariablesAsync(parentRef);
            currentVar = children.FirstOrDefault(v => string.Equals(v.Name, segments[i], StringComparison.Ordinal));
            if (currentVar is null)
            {
                return null;
            }
        }

        // If the RHS is a complex expression (not literal null/bool/number/string), try evaluating it first.
        var valueToSet = rawValueExpr;
        if (!string.Equals(rawValueExpr, "null", StringComparison.Ordinal) &&
            !string.Equals(rawValueExpr, "true", StringComparison.Ordinal) &&
            !string.Equals(rawValueExpr, "false", StringComparison.Ordinal) &&
            !rawValueExpr.StartsWith('"') &&
            !double.TryParse(rawValueExpr, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _))
        {
            var eval = await _debugService.EvaluateAsync(rawValueExpr, DebugEvaluateContext.Repl);
            if (!eval.IsError && !string.IsNullOrEmpty(eval.Result))
            {
                valueToSet = eval.Result;
            }
        }

        return await _debugService.SetVariableAsync(parentRef, currentVar.Name, valueToSet);
    }

    private void AppendLine(string text, bool isMuted, bool isError)
    {
        var tb = new TextBlock
        {
            Text = text,
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap
        };

        if (isError)
        {
            tb.Bind(TextBlock.ForegroundProperty, tb.GetResourceObservable("Token.Diagnostic.Error"));
        }
        else if (isMuted)
        {
            tb.Classes.Add("muted");
        }

        _historyPanel.Children.Add(tb);
        _scrollViewer.ScrollToEnd();
    }
}
