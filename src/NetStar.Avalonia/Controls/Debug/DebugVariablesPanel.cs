using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using NetStar.Core.Debug;
using NetStar.Sdk;

namespace NetStar.Avalonia.Controls.Debug;

/// <summary>
/// Displays scopes (Locals, Arguments, Statics) and lazy-expanded variables for the active stack frame.
/// </summary>
public sealed class DebugVariablesPanel : UserControl
{
    private readonly TreeView _tree = new() { Background = Brushes.Transparent, BorderThickness = new Thickness(0) };
    private readonly TextBlock _statusText = new() { Classes = { "muted" }, FontSize = 11.5, Margin = new Thickness(8, 6) };
    private DebugService? _debugService;

    public DebugVariablesPanel()
    {
        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        Grid.SetRow(_statusText, 0);
        Grid.SetRow(_tree, 1);
        root.Children.Add(_statusText);
        root.Children.Add(_tree);
        Content = root;

        _statusText.Text = "Not paused.";
    }

    public void Initialize(DebugService debugService)
    {
        if (_debugService is not null)
        {
            _debugService.ActiveFrameChanged -= OnActiveFrameChanged;
            _debugService.StateChanged -= OnStateChanged;
        }

        _debugService = debugService;
        _debugService.ActiveFrameChanged += OnActiveFrameChanged;
        _debugService.StateChanged += OnStateChanged;
        Refresh();
    }

    private void OnStateChanged(object? sender, DebugSessionState state)
    {
        if (state != DebugSessionState.Paused)
        {
            Dispatcher.UIThread.Post(Refresh);
        }
    }

    private void OnActiveFrameChanged(object? sender, DebugStackFrame? frame) =>
        Dispatcher.UIThread.Post(Refresh);

    public async void Refresh()
    {
        _tree.Items.Clear();
        if (_debugService is null || _debugService.State != DebugSessionState.Paused || _debugService.ActiveFrameId is null)
        {
            _statusText.IsVisible = true;
            _statusText.Text = _debugService?.State == DebugSessionState.Running ? "Running..." : "Not paused.";
            return;
        }

        try
        {
            var scopes = await _debugService.GetScopesAsync(_debugService.ActiveFrameId.Value);
            _statusText.IsVisible = scopes.Count == 0;
            if (scopes.Count == 0)
            {
                _statusText.Text = "No variables in scope.";
                return;
            }

            foreach (var scope in scopes)
            {
                var scopeItem = CreateLazyNode(scope.Name, string.Empty, null, scope.VariablesReference, isExpanded: !scope.Expensive);
                _tree.Items.Add(scopeItem);
                if (!scope.Expensive)
                {
                    await PopulateChildrenAsync(scopeItem, scope.VariablesReference);
                }
            }
        }
        catch (Exception ex)
        {
            _statusText.IsVisible = true;
            _statusText.Text = ex.Message;
        }
    }

    private TreeViewItem CreateLazyNode(string name, string value, string? type, int variablesReference, bool isExpanded = false)
    {
        var label = string.IsNullOrEmpty(value)
            ? name
            : string.IsNullOrWhiteSpace(type)
                ? $"{name} = {value}"
                : $"{name} = {value}  ({type})";

        var item = new TreeViewItem
        {
            Header = new TextBlock { Text = label, FontSize = 11.5 },
            IsExpanded = isExpanded
        };

        if (variablesReference > 0)
        {
            var loaded = false;
            item.Items.Add(new TreeViewItem { Header = new TextBlock { Text = "Loading...", Classes = { "muted" }, FontSize = 11 } });
            item.PropertyChanged += async (_, e) =>
            {
                if (e.Property == TreeViewItem.IsExpandedProperty && item.IsExpanded && !loaded)
                {
                    loaded = true;
                    await PopulateChildrenAsync(item, variablesReference);
                }
            };
        }

        return item;
    }

    private async Task PopulateChildrenAsync(TreeViewItem parent, int variablesReference)
    {
        if (_debugService is null)
        {
            return;
        }

        var children = await _debugService.GetVariablesAsync(variablesReference);
        parent.Items.Clear();
        foreach (var v in children)
        {
            parent.Items.Add(CreateLazyNode(v.Name, v.Value, v.Type, v.VariablesReference));
        }
    }
}
