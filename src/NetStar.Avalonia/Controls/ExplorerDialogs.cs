using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using NetStar.Avalonia.Localization;
using NetStar.Core.Explorer;

namespace NetStar.Avalonia.Controls;

internal enum FileConflictChoice
{
    Cancel,
    ReloadFromDisk,
    SaveCurrentVersion
}

internal enum UnsavedChangesChoice
{
    Cancel,
    Discard,
    SaveAll
}

internal static class ExplorerDialogs
{
    public static async Task<string?> ShowTextInputAsync(
        Window? owner,
        string title,
        string label,
        string initialValue,
        string confirmText)
    {
        string? result = null;
        var dialog = CreateBaseDialog(title, 420, 190);

        var input = new TextBox
        {
            Classes = { "shadcn" },
            Text = initialValue
        };

        var errorText = new TextBlock
        {
            FontSize = 11.5,
            Foreground = Application.Current?.FindResource("Token.Diagnostic.Error") as IBrush,
            IsVisible = false,
            TextWrapping = TextWrapping.Wrap
        };

        var cancelBtn = new Button
        {
            Classes = { "secondary" },
            Content = Loc.Get("wizard.cancel")
        };
        cancelBtn.Click += (_, _) => dialog.Close();

        var okBtn = new Button
        {
            Classes = { "primary" },
            Content = confirmText
        };

        void Submit()
        {
            var val = input.Text?.Trim();
            if (string.IsNullOrWhiteSpace(val))
            {
                errorText.Text = Loc.Get("explorer.error.nameEmpty");
                errorText.IsVisible = true;
                return;
            }

            result = val;
            dialog.Close();
        }

        okBtn.Click += (_, _) => Submit();
        input.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                Submit();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                dialog.Close();
                e.Handled = true;
            }
        };

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
            Children = { cancelBtn, okBtn }
        };

        dialog.Content = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 12,
            Children =
            {
                new TextBlock { Text = label, FontSize = 13, FontWeight = FontWeight.Medium },
                input,
                errorText,
                buttons
            }
        };

        dialog.Opened += (_, _) =>
        {
            input.Focus();
            input.SelectAll();
        };

        if (owner is not null)
        {
            await dialog.ShowDialog(owner);
        }
        else
        {
            dialog.Show();
        }

        return result;
    }

    public static async Task<bool> ShowConfirmDeleteAsync(
        Window? owner,
        string name,
        bool isDirectory)
    {
        var confirmed = false;
        var dialog = CreateBaseDialog(Loc.Get("explorer.ctx.delete"), 420, 180);

        var message = isDirectory
            ? Loc.Format("explorer.confirmDeleteFolder", name)
            : Loc.Format("explorer.confirmDeleteFile", name);

        var cancelBtn = new Button
        {
            Classes = { "secondary" },
            Content = Loc.Get("wizard.cancel")
        };
        cancelBtn.Click += (_, _) => dialog.Close();

        var deleteBtn = new Button
        {
            Classes = { "primary" },
            Content = Loc.Get("explorer.ctx.delete")
        };
        deleteBtn.Click += (_, _) =>
        {
            confirmed = true;
            dialog.Close();
        };

        dialog.Content = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 16,
            Children =
            {
                new TextBlock
                {
                    Text = message,
                    FontSize = 13,
                    TextWrapping = TextWrapping.Wrap
                },
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Spacing = 8,
                    Children = { cancelBtn, deleteBtn }
                }
            }
        };

        if (owner is not null)
        {
            await dialog.ShowDialog(owner);
        }

        return confirmed;
    }

    public static async Task ShowPropertiesAsync(
        Window? owner,
        FileSystemEntryProperties props)
    {
        var dialog = CreateBaseDialog(Loc.Format("explorer.props.title", props.Name), 480, 320);

        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("140,*"),
            RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto,Auto,Auto,Auto")
        };

        var row = 0;
        AddRow(grid, row++, Loc.Get("explorer.props.name"), props.Name);
        AddRow(grid, row++, Loc.Get("explorer.props.type"),
            props.IsDirectory ? Loc.Get("explorer.props.typeFolder") : Loc.Get("explorer.props.typeFile"));
        AddRow(grid, row++, Loc.Get("explorer.props.path"), props.FullPath);
        AddRow(grid, row++, Loc.Get("explorer.props.size"),
            $"{FileSystemOperations.FormatSize(props.SizeBytes)} ({props.SizeBytes:N0} B)");

        if (props.IsDirectory)
        {
            AddRow(grid, row++, Loc.Get("explorer.props.contains"),
                Loc.Format("explorer.props.containsValue", props.FileCount, props.DirectoryCount));
        }

        AddRow(grid, row++, Loc.Get("explorer.props.created"), props.CreatedUtc.ToLocalTime().ToString("g"));
        AddRow(grid, row++, Loc.Get("explorer.props.modified"), props.ModifiedUtc.ToLocalTime().ToString("g"));

        var closeBtn = new Button
        {
            Classes = { "primary" },
            Content = Loc.Get("common.close"),
            HorizontalAlignment = HorizontalAlignment.Right
        };
        closeBtn.Click += (_, _) => dialog.Close();

        dialog.Content = new DockPanel
        {
            Margin = new Thickness(20),
            LastChildFill = true,
            Children =
            {
                closeBtn
            }
        };
        DockPanel.SetDock(closeBtn, Dock.Bottom);
        ((DockPanel)dialog.Content).Children.Add(new ScrollViewer
        {
            Margin = new Thickness(0, 0, 0, 12),
            Content = new Border
            {
                Classes = { "card" },
                Padding = new Thickness(14),
                Child = grid
            }
        });

        if (owner is not null)
        {
            await dialog.ShowDialog(owner);
        }
        else
        {
            dialog.Show();
        }
    }

    public static async Task ShowErrorAsync(Window? owner, string message)
    {
        var dialog = CreateBaseDialog(Loc.Get("explorer.error.title"), 420, 170);
        var closeBtn = new Button
        {
            Classes = { "primary" },
            Content = Loc.Get("common.close"),
            HorizontalAlignment = HorizontalAlignment.Right
        };
        closeBtn.Click += (_, _) => dialog.Close();

        dialog.Content = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 14,
            Children =
            {
                new TextBlock
                {
                    Text = message,
                    FontSize = 12.5,
                    Foreground = Application.Current?.FindResource("Token.Diagnostic.Error") as IBrush,
                    TextWrapping = TextWrapping.Wrap
                },
                closeBtn
            }
        };

        if (owner is not null)
        {
            await dialog.ShowDialog(owner);
        }
    }

    public static async Task<FileConflictChoice> ShowFileConflictAsync(Window? owner, string fileName)
    {
        var choice = FileConflictChoice.Cancel;
        var dialog = CreateBaseDialog(Loc.Get("dialog.fileConflict.title"), 480, 210);

        var saveCurrentBtn = new Button
        {
            Classes = { "secondary" },
            Content = Loc.Get("dialog.fileConflict.saveCurrent"),
            VerticalContentAlignment = VerticalAlignment.Center
        };
        saveCurrentBtn.Click += (_, _) =>
        {
            choice = FileConflictChoice.SaveCurrentVersion;
            dialog.Close();
        };

        var reloadBtn = new Button
        {
            Classes = { "primary" },
            Content = Loc.Get("dialog.fileConflict.reload"),
            VerticalContentAlignment = VerticalAlignment.Center
        };
        reloadBtn.Click += (_, _) =>
        {
            choice = FileConflictChoice.ReloadFromDisk;
            dialog.Close();
        };

        dialog.Content = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 16,
            Children =
            {
                new TextBlock
                {
                    Text = Loc.Format("dialog.fileConflict.message", fileName),
                    FontSize = 13,
                    TextWrapping = TextWrapping.Wrap
                },
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Spacing = 8,
                    Children = { saveCurrentBtn, reloadBtn }
                }
            }
        };

        if (owner is not null)
        {
            await dialog.ShowDialog(owner);
        }

        return choice;
    }

    public static async Task<UnsavedChangesChoice> ShowUnsavedChangesAsync(
        Window? owner,
        IReadOnlyList<string> fileNames)
    {
        var choice = UnsavedChangesChoice.Cancel;
        var count = fileNames.Count;
        var previewList = string.Join("\n", fileNames.Take(8).Select(n => $"• {n}"));
        if (count > 8)
        {
            previewList += $"\n• … (+{count - 8})";
        }

        var dialog = new Window
        {
            Title = "Unsaved Changes",
            Width = 460,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = Application.Current?.FindResource("Theme.Background") as IBrush
        };

        var cancelBtn = new Button
        {
            Classes = { "secondary" },
            Content = "Cancel",
            MinWidth = 84,
            VerticalContentAlignment = VerticalAlignment.Center,
            HorizontalContentAlignment = HorizontalAlignment.Center
        };
        cancelBtn.Click += (_, _) =>
        {
            choice = UnsavedChangesChoice.Cancel;
            dialog.Close();
        };

        var discardBtn = new Button
        {
            Classes = { "destructive" },
            Content = "Don't Save",
            MinWidth = 96,
            VerticalContentAlignment = VerticalAlignment.Center,
            HorizontalContentAlignment = HorizontalAlignment.Center
        };
        discardBtn.Click += (_, _) =>
        {
            choice = UnsavedChangesChoice.Discard;
            dialog.Close();
        };

        var saveBtn = new Button
        {
            Classes = { "primary" },
            Content = count == 1 ? "Save" : "Save All",
            MinWidth = 84,
            VerticalContentAlignment = VerticalAlignment.Center,
            HorizontalContentAlignment = HorizontalAlignment.Center
        };
        saveBtn.Click += (_, _) =>
        {
            choice = UnsavedChangesChoice.SaveAll;
            dialog.Close();
        };

        dialog.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                choice = UnsavedChangesChoice.Cancel;
                dialog.Close();
                e.Handled = true;
            }
            else if (e.Key == Key.Enter)
            {
                choice = UnsavedChangesChoice.SaveAll;
                dialog.Close();
                e.Handled = true;
            }
        };

        var message = count == 1
            ? "You have unsaved changes. Do you want to save before closing?"
            : $"You have unsaved changes in {count} open documents. Do you want to save them before closing?";

        var fileListText = new TextBlock
        {
            Text = previewList,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap
        };
        fileListText.Bind(TextBlock.ForegroundProperty, fileListText.GetResourceObservable("Theme.CardForeground"));

        var fileListCard = new Border
        {
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 10),
            Child = fileListText
        };
        fileListCard.Bind(Border.BackgroundProperty, fileListCard.GetResourceObservable("Theme.Card"));
        fileListCard.Bind(Border.BorderBrushProperty, fileListCard.GetResourceObservable("Theme.Border"));

        var footer = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
            Margin = new Thickness(0, 4, 0, 0),
            Children = { cancelBtn, discardBtn, saveBtn }
        };

        dialog.Content = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 14,
            Children =
            {
                new TextBlock
                {
                    Text = message,
                    FontSize = 13.5,
                    FontWeight = FontWeight.SemiBold,
                    TextWrapping = TextWrapping.Wrap
                },
                fileListCard,
                footer
            }
        };

        dialog.Opened += (_, _) => saveBtn.Focus();

        if (owner is not null)
        {
            await dialog.ShowDialog(owner);
        }

        return choice;
    }

    private static Window CreateBaseDialog(string title, double width, double height) => new()
    {
        Title = title,
        Width = width,
        Height = height,
        CanResize = false,
        WindowStartupLocation = WindowStartupLocation.CenterOwner,
        Background = Application.Current?.FindResource("Theme.Background") as IBrush
    };

    private static void AddRow(Grid grid, int row, string label, string value)
    {
        var labelTb = new TextBlock
        {
            Text = label,
            FontSize = 12,
            Classes = { "muted" },
            Margin = new Thickness(0, 4, 12, 4),
            VerticalAlignment = VerticalAlignment.Top
        };
        Grid.SetRow(labelTb, row);
        Grid.SetColumn(labelTb, 0);

        var valueTb = new TextBlock
        {
            Text = value,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 4)
        };
        Grid.SetRow(valueTb, row);
        Grid.SetColumn(valueTb, 1);

        grid.Children.Add(labelTb);
        grid.Children.Add(valueTb);
    }
}
