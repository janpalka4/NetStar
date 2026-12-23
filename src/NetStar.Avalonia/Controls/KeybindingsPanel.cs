using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using NetStar.Core.Settings;

namespace NetStar.Avalonia.Controls;

/// <summary>
/// shadcn-styled Keybindings tab for Preferences window supporting presets
/// (<c>VisualStudio</c>, <c>Rider</c>, <c>VsCode</c>), editable gestures, live conflict detection,
/// and persistence to <c>keybindings.json</c>.
/// </summary>
public sealed class KeybindingsPanel : UserControl
{
    private KeybindingService _service = new();
    private readonly ComboBox _presetBox = new();
    private readonly StackPanel _rowsPanel = new() { Spacing = 6 };
    private readonly TextBlock _conflictText = new() { FontSize = 11.5, IsVisible = false, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _statusText = new() { FontSize = 11.5, Classes = { "muted" } };
    private string _storagePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ns", "keybindings.json");

    public KeybindingsPanel()
    {
        _service.LoadOverridesFromFile(_storagePath);

        _presetBox.ItemsSource = Enum.GetValues<KeybindingPreset>();
        _presetBox.SelectedItem = _service.ActivePreset;
        _presetBox.MinWidth = 160;
        _presetBox.SelectionChanged += (_, _) =>
        {
            if (_presetBox.SelectedItem is KeybindingPreset preset)
            {
                _service.ApplyPreset(preset);
                RebuildRows();
                UpdateConflicts();
                _statusText.Text = $"Preset '{preset}' applied (click Save to persist).";
            }
        };

        var saveBtn = new Button
        {
            Classes = { "primary" },
            Content = "Save keybindings.json",
            VerticalContentAlignment = VerticalAlignment.Center
        };
        saveBtn.Click += (_, _) =>
        {
            try
            {
                _service.SaveToFile(_storagePath);
                _statusText.Text = $"Saved to {_storagePath}";
            }
            catch (Exception ex)
            {
                _statusText.Text = $"Save failed: {ex.Message}";
            }
        };

        var header = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            Children =
            {
                new TextBlock { Text = "Preset:", VerticalAlignment = VerticalAlignment.Center, FontSize = 12.5 },
                _presetBox,
                saveBtn
            }
        };

        _conflictText.Bind(TextBlock.ForegroundProperty, _conflictText.GetResourceObservable("Token.Diagnostic.Warning"));

        var scroll = new ScrollViewer
        {
            Content = _rowsPanel,
            VerticalScrollBarVisibility = global::Avalonia.Controls.Primitives.ScrollBarVisibility.Auto
        };

        var root = new Grid
        {
            RowDefinitions = RowDefinitions.Parse("Auto,Auto,*,Auto"),
            Margin = new Thickness(0, 12, 0, 0)
        };
        Grid.SetRow(header, 0);
        Grid.SetRow(_conflictText, 1);
        Grid.SetRow(scroll, 2);
        Grid.SetRow(_statusText, 3);
        _conflictText.Margin = new Thickness(0, 8, 0, 4);
        scroll.Margin = new Thickness(0, 8, 0, 8);
        root.Children.Add(header);
        root.Children.Add(_conflictText);
        root.Children.Add(scroll);
        root.Children.Add(_statusText);
        Content = root;

        RebuildRows();
        UpdateConflicts();
    }

    public void AttachService(KeybindingService service)
    {
        _service = service ?? throw new ArgumentNullException(nameof(service));
        _presetBox.SelectedItem = _service.ActivePreset;
        RebuildRows();
        UpdateConflicts();
    }

    public void SetStoragePath(string path)
    {
        _storagePath = path;
        _service.LoadOverridesFromFile(_storagePath);
        RebuildRows();
        UpdateConflicts();
    }

    private void RebuildRows()
    {
        _rowsPanel.Children.Clear();
        foreach (var entry in _service.Bindings.OrderBy(b => b.CommandId, StringComparer.Ordinal))
        {
            var cmdLabel = new TextBlock
            {
                Text = entry.CommandId,
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center
            };

            var gestureBox = new TextBox
            {
                Classes = { "shadcn" },
                Text = entry.Gesture,
                Width = 180
            };
            var cmdId = entry.CommandId;
            gestureBox.TextChanged += (_, _) =>
            {
                var g = gestureBox.Text?.Trim();
                if (!string.IsNullOrWhiteSpace(g))
                {
                    _service.SetBinding(cmdId, g, entry.When);
                    UpdateConflicts();
                }
            };

            var row = new Grid { ColumnDefinitions = ColumnDefinitions.Parse("*,Auto") };
            Grid.SetColumn(cmdLabel, 0);
            Grid.SetColumn(gestureBox, 1);
            row.Children.Add(cmdLabel);
            row.Children.Add(gestureBox);
            _rowsPanel.Children.Add(row);
        }
    }

    private void UpdateConflicts()
    {
        var conflicts = _service.DetectConflicts();
        if (conflicts.Count == 0)
        {
            _conflictText.IsVisible = false;
            return;
        }

        _conflictText.IsVisible = true;
        _conflictText.Text = "Conflicts: " + string.Join("; ",
            conflicts.Select(c => $"{c.Gesture} ({string.Join(", ", c.CommandIds)})"));
    }
}
