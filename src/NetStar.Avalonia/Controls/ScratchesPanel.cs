using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace NetStar.Avalonia.Controls;

/// <summary>
/// Universal dockable Scratches panel.
/// Provides a single "+" button with unique default naming (format detected automatically by extension/content),
/// checkboxes for bulk deletion, and direct execution of standalone C# (<c>.cs</c>) scratch files.
/// </summary>
public sealed class ScratchesPanel : UserControl
{
    private readonly StackPanel _listPanel = new() { Spacing = 2, Margin = new Thickness(8, 6) };
    private readonly HashSet<string> _selectedFiles = new(StringComparer.OrdinalIgnoreCase);
    private readonly Button _deleteSelectedBtn;
    private string? _scratchesDirectory;

    public event EventHandler<string>? OpenFileRequested;
    public event EventHandler<string>? NewScratchNamedRequested;
    public event EventHandler<string>? RunCSharpScratchRequested;

    public ScratchesPanel()
    {
        var addBtn = MakeToolbarButton("+", "primary", async () => await PromptNewScratchAsync());
        addBtn.MinWidth = 30;
        ToolTip.SetTip(addBtn, "New scratch file (e.g. scratch-1.cs, scratch-2.sql, scratch-3.json)");

        var refreshBtn = MakeToolbarButton("Refresh", "ghost", Refresh);

        _deleteSelectedBtn = MakeToolbarButton("Delete", "secondary", DeleteSelected);
        _deleteSelectedBtn.IsVisible = false;

        var toolbar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Margin = new Thickness(8, 6),
            VerticalAlignment = VerticalAlignment.Center,
            Children = { addBtn, refreshBtn, _deleteSelectedBtn }
        };

        var topArea = new Border
        {
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = toolbar
        };
        topArea.Bind(Border.BorderBrushProperty, topArea.GetResourceObservable("Theme.Border"));

        var scroller = new ScrollViewer
        {
            Content = _listPanel,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        Grid.SetRow(topArea, 0);
        Grid.SetRow(scroller, 1);
        root.Children.Add(topArea);
        root.Children.Add(scroller);
        Content = root;
    }

    public void SetDirectory(string? directory)
    {
        _scratchesDirectory = directory;
        _selectedFiles.Clear();
        Refresh();
    }

    public void Refresh() => Dispatcher.UIThread.Post(RebuildList);

    private string GenerateUniqueDefaultName()
    {
        var dir = _scratchesDirectory;
        var index = 1;
        while (true)
        {
            var candidate = $"scratch-{index}.txt";
            if (string.IsNullOrWhiteSpace(dir) || !File.Exists(Path.Combine(dir, candidate)))
            {
                return candidate;
            }

            index++;
        }
    }

    private async Task PromptNewScratchAsync()
    {
        var defaultName = GenerateUniqueDefaultName();
        var owner = TopLevel.GetTopLevel(this) as Window;
        if (owner is null)
        {
            NewScratchNamedRequested?.Invoke(this, defaultName);
            return;
        }

        var nameBox = new TextBox { Text = defaultName, FontSize = 12 };
        var dlg = new Window
        {
            Title = "New Scratch File",
            Width = 380,
            Height = 165,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        dlg.Bind(BackgroundProperty, dlg.GetResourceObservable("Theme.Background"));

        var cancelBtn = MakeToolbarButton("Cancel", "secondary", () => dlg.Close(null));
        var createBtn = MakeToolbarButton("Create", "primary", () => dlg.Close(nameBox.Text?.Trim()));

        nameBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                dlg.Close(nameBox.Text?.Trim());
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                dlg.Close(null);
                e.Handled = true;
            }
        };

        var body = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                new TextBlock { Text = "Enter filename (format is detected automatically):", Classes = { "muted" }, FontSize = 11.5 },
                nameBox
            }
        };
        var footer = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 6,
            Margin = new Thickness(0, 12, 0, 0),
            Children = { cancelBtn, createBtn }
        };

        var root = new Grid { RowDefinitions = new RowDefinitions("*,Auto") };
        Grid.SetRow(body, 0);
        Grid.SetRow(footer, 1);
        root.Children.Add(body);
        root.Children.Add(footer);
        dlg.Content = new Border { Classes = { "card" }, Margin = new Thickness(14), Padding = new Thickness(14), Child = root };
        dlg.Opened += (_, _) =>
        {
            nameBox.Focus();
            var dot = defaultName.LastIndexOf('.');
            if (dot > 0)
            {
                nameBox.SelectionStart = 0;
                nameBox.SelectionEnd = dot;
            }
        };

        var chosen = await dlg.ShowDialog<string?>(owner);
        if (!string.IsNullOrWhiteSpace(chosen))
        {
            NewScratchNamedRequested?.Invoke(this, chosen);
        }
    }

    private void DeleteSelected()
    {
        foreach (var file in _selectedFiles.ToList())
        {
            try
            {
                if (File.Exists(file))
                {
                    File.Delete(file);
                }
            }
            catch
            {
            }
        }

        _selectedFiles.Clear();
        RebuildList();
    }

    private void UpdateDeleteButton()
    {
        var count = _selectedFiles.Count;
        _deleteSelectedBtn.IsVisible = count > 0;
        _deleteSelectedBtn.Content = count == 1 ? "Delete (1)" : $"Delete ({count})";
    }

    private void RebuildList()
    {
        _listPanel.Children.Clear();
        if (string.IsNullOrWhiteSpace(_scratchesDirectory) || !Directory.Exists(_scratchesDirectory))
        {
            _selectedFiles.Clear();
            UpdateDeleteButton();
            ShowEmptyMessage();
            return;
        }

        var files = Directory.EnumerateFiles(_scratchesDirectory)
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .ToList();

        _selectedFiles.RemoveWhere(f => !files.Contains(f, StringComparer.OrdinalIgnoreCase));
        UpdateDeleteButton();

        if (files.Count == 0)
        {
            ShowEmptyMessage();
            return;
        }

        foreach (var file in files)
        {
            var ext = Path.GetExtension(file).ToLowerInvariant();
            var isCSharp = ext == ".cs";

            var row = new DockPanel { LastChildFill = true, Margin = new Thickness(2, 1) };

            var check = new CheckBox
            {
                IsChecked = _selectedFiles.Contains(file),
                MinHeight = 0,
                Padding = new Thickness(0),
                Margin = new Thickness(0, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            check.IsCheckedChanged += (_, _) =>
            {
                if (check.IsChecked == true) _selectedFiles.Add(file);
                else _selectedFiles.Remove(file);
                UpdateDeleteButton();
            };
            DockPanel.SetDock(check, Dock.Left);
            row.Children.Add(check);

            var rightActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
            if (isCSharp)
            {
                var runBtn = MakeToolbarButton("▶ Run", "primary", () => RunCSharpScratchRequested?.Invoke(this, file));
                runBtn.FontSize = 10.5;
                runBtn.MinHeight = 24;
                runBtn.Padding = new Thickness(7, 2);
                rightActions.Children.Add(runBtn);
            }

            DockPanel.SetDock(rightActions, Dock.Right);
            row.Children.Add(rightActions);

            var openBtn = new Button
            {
                Content = Path.GetFileName(file),
                Classes = { "ghost" },
                HorizontalAlignment = HorizontalAlignment.Left,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center,
                FontSize = 11.5,
                MinHeight = 24,
                Padding = new Thickness(6, 2)
            };
            openBtn.Click += (_, _) => OpenFileRequested?.Invoke(this, file);
            row.Children.Add(openBtn);

            _listPanel.Children.Add(row);
        }
    }

    private void ShowEmptyMessage()
    {
        _listPanel.Children.Add(new TextBlock
        {
            Text = "No scratch files yet. Click + to create one.",
            Classes = { "muted" },
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(4, 8)
        });
    }

    private static Button MakeToolbarButton(string label, string cls, Action onClick)
    {
        var btn = new Button
        {
            Content = label,
            Classes = { cls },
            FontSize = 11.5,
            MinHeight = 26,
            Padding = new Thickness(8, 3),
            VerticalAlignment = VerticalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            HorizontalContentAlignment = HorizontalAlignment.Center
        };
        btn.Click += (_, _) => onClick();
        return btn;
    }
}
