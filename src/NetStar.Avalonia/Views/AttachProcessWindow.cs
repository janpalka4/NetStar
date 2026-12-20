using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using NetStar.Core.Debug;
using NetStar.Sdk;

namespace NetStar.Avalonia.Views;

/// <summary>
/// Modal dialog for selecting a running .NET process and attaching the debugger (Ctrl+Alt+P).
/// </summary>
public sealed class AttachProcessWindow : Window
{
    private readonly DebugService _debugService;
    private readonly TextBox _filterBox = new() { Watermark = "Filter by name, PID, or command line...", FontSize = 12, Height = 28 };
    private readonly ListBox _processList = new() { Background = Brushes.Transparent };
    private readonly TextBlock _statusText = new() { Classes = { "muted" }, FontSize = 11.5 };
    private readonly Button _attachButton = new() { Content = "Attach", Classes = { "primary" }, Height = 28, Padding = new Thickness(14, 2), IsEnabled = false };

    private IReadOnlyList<DebugProcessInfo> _allProcesses = [];

    public int? SelectedProcessId { get; private set; }

    public AttachProcessWindow(DebugService debugService)
    {
        _debugService = debugService;
        Title = "Attach to Process";
        Width = 620;
        Height = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        this.Bind(BackgroundProperty, this.GetResourceObservable("Theme.Background"));

        var refreshBtn = new Button { Content = "Refresh", Classes = { "secondary" }, Height = 28, Padding = new Thickness(10, 2) };
        refreshBtn.Click += async (_, _) => await LoadProcessesAsync();

        var topBar = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(0, 0, 0, 8) };
        _filterBox.Margin = new Thickness(0, 0, 8, 0);
        Grid.SetColumn(_filterBox, 0);
        Grid.SetColumn(refreshBtn, 1);
        topBar.Children.Add(_filterBox);
        topBar.Children.Add(refreshBtn);

        _filterBox.TextChanged += (_, _) => ApplyFilter();
        _processList.SelectionChanged += (_, _) => _attachButton.IsEnabled = _processList.SelectedItem is ProcessItem;
        _processList.DoubleTapped += (_, _) => ConfirmAttach();

        var listBorder = new Border
        {
            Classes = { "card" },
            Padding = new Thickness(4),
            Child = _processList
        };

        var cancelBtn = new Button { Content = "Cancel", Classes = { "ghost" }, Height = 28, Padding = new Thickness(12, 2) };
        cancelBtn.Click += (_, _) => Close(null);
        _attachButton.Click += (_, _) => ConfirmAttach();

        var footer = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), Margin = new Thickness(0, 10, 0, 0) };
        Grid.SetColumn(_statusText, 0);
        Grid.SetColumn(cancelBtn, 1);
        Grid.SetColumn(_attachButton, 2);
        _statusText.VerticalAlignment = VerticalAlignment.Center;
        cancelBtn.Margin = new Thickness(0, 0, 6, 0);
        footer.Children.Add(_statusText);
        footer.Children.Add(cancelBtn);
        footer.Children.Add(_attachButton);

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto"), Margin = new Thickness(16) };
        Grid.SetRow(topBar, 0);
        Grid.SetRow(listBorder, 1);
        Grid.SetRow(footer, 2);
        root.Children.Add(topBar);
        root.Children.Add(listBorder);
        root.Children.Add(footer);
        Content = root;

        Opened += async (_, _) => await LoadProcessesAsync();
    }

    private async Task LoadProcessesAsync()
    {
        _statusText.Text = "Scanning processes...";
        _allProcesses = await _debugService.ListProcessesAsync();
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        var filter = _filterBox.Text?.Trim();
        var filtered = string.IsNullOrEmpty(filter)
            ? _allProcesses
            : _allProcesses.Where(p =>
                p.Name.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                p.ProcessId.ToString().Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                (p.CommandLine?.Contains(filter, StringComparison.OrdinalIgnoreCase) ?? false)).ToList();

        _processList.ItemsSource = filtered.Select(p => new ProcessItem(p)).ToList();
        _statusText.Text = $"{filtered.Count} process(es) found.";
    }

    private void ConfirmAttach()
    {
        if (_processList.SelectedItem is ProcessItem item)
        {
            SelectedProcessId = item.Info.ProcessId;
            Close(item.Info.ProcessId);
        }
    }

    private sealed record ProcessItem(DebugProcessInfo Info)
    {
        public override string ToString() =>
            string.IsNullOrWhiteSpace(Info.CommandLine)
                ? $"[{Info.ProcessId}] {Info.Name}"
                : $"[{Info.ProcessId}] {Info.Name} — {Info.CommandLine}";
    }
}
