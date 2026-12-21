using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using NetStar.Core.Debug;
using NetStar.Sdk;

namespace NetStar.Avalonia.Controls.Debug;

/// <summary>
/// Displays loaded runtime modules and their symbol (PDB) status for the active debug session.
/// </summary>
public sealed class DebugModulesPanel : UserControl
{
    private readonly ListBox _list = new() { Background = Brushes.Transparent, BorderThickness = new Thickness(0) };
    private readonly TextBlock _statusText = new() { Classes = { "muted" }, FontSize = 11.5, Margin = new Thickness(8, 6) };
    private DebugService? _debugService;

    public DebugModulesPanel()
    {
        var refreshBtn = new Button { Content = "Refresh", Classes = { "secondary" }, Height = 26, Padding = new Thickness(8, 2), FontSize = 11.5 };
        refreshBtn.Click += (_, _) => Refresh();

        var header = new Border
        {
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(8, 6),
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Children =
                {
                    new TextBlock { Text = "Loaded Modules & Symbols", Classes = { "muted" }, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center },
                    refreshBtn
                }
            }
        };
        header.Bind(Border.BorderBrushProperty, header.GetResourceObservable("Theme.Border"));

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*") };
        Grid.SetRow(header, 0);
        Grid.SetRow(_statusText, 1);
        Grid.SetRow(_list, 2);
        root.Children.Add(header);
        root.Children.Add(_statusText);
        root.Children.Add(_list);
        Content = root;

        _statusText.Text = "No active debug session.";
    }

    public void Initialize(DebugService debugService)
    {
        if (_debugService is not null)
        {
            _debugService.StateChanged -= OnStateChanged;
        }

        _debugService = debugService;
        _debugService.StateChanged += OnStateChanged;
        Refresh();
    }

    private void OnStateChanged(object? sender, DebugSessionState state) =>
        Dispatcher.UIThread.Post(Refresh);

    public async void Refresh()
    {
        _list.ItemsSource = null;
        if (_debugService is null || _debugService.State is DebugSessionState.Idle or DebugSessionState.Starting)
        {
            _statusText.IsVisible = true;
            _statusText.Text = "No active debug session.";
            return;
        }

        try
        {
            var modules = await _debugService.GetModulesAsync();
            var items = modules.Select(m => new ModuleItem(m)).ToList();
            _list.ItemsSource = items;
            _statusText.IsVisible = items.Count == 0;
            if (items.Count == 0)
            {
                _statusText.Text = "No modules reported.";
            }
        }
        catch (Exception ex)
        {
            _statusText.IsVisible = true;
            _statusText.Text = ex.Message;
        }
    }

    private sealed record ModuleItem(DebugModuleInfo Info)
    {
        public override string ToString()
        {
            var sym = string.IsNullOrWhiteSpace(Info.SymbolStatus) ? "unknown symbols" : Info.SymbolStatus;
            var opt = Info.IsOptimized ? " · optimized" : string.Empty;
            var ver = string.IsNullOrWhiteSpace(Info.Version) ? string.Empty : $" v{Info.Version}";
            return $"{Info.Name}{ver}  [{sym}{opt}]  {Info.Path}";
        }
    }
}
