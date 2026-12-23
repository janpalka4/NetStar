using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using NetStar.Core.Editor;
using NetStar.Core.Workspace;

namespace NetStar.Avalonia.Controls.Editor;

/// <summary>
/// shadcn-styled Local History viewer allowing users to inspect diffs against saved snapshots
/// under <c>.ns/history/</c> and restore any previous version.
/// </summary>
internal static class LocalHistoryDialog
{
    public static async Task<string?> ShowAsync(
        Window? owner,
        LocalHistoryService historyService,
        string filePath,
        string currentText)
    {
        string? restoredContent = null;
        var snapshots = historyService.GetSnapshots(filePath);

        var dialog = new Window
        {
            Title = $"Local History — {Path.GetFileName(filePath)}",
            Width = 760,
            Height = 480,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = Application.Current?.FindResource("Theme.Background") as IBrush
        };

        var diffPanel = new StackPanel { Spacing = 1 };
        var listPanel = new StackPanel { Spacing = 4 };
        string? selectedContent = null;

        var restoreBtn = new Button
        {
            Classes = { "primary" },
            Content = "Restore Selected",
            IsEnabled = false,
            VerticalContentAlignment = VerticalAlignment.Center
        };
        restoreBtn.Click += (_, _) =>
        {
            restoredContent = selectedContent;
            dialog.Close();
        };

        var closeBtn = new Button
        {
            Classes = { "secondary" },
            Content = "Close",
            VerticalContentAlignment = VerticalAlignment.Center
        };
        closeBtn.Click += (_, _) => dialog.Close();

        async Task LoadSnapshotAsync(LocalHistoryEntry entry)
        {
            selectedContent = await historyService.ReadSnapshotAsync(entry);
            restoreBtn.IsEnabled = true;
            diffPanel.Children.Clear();

            var hunks = DiffHunkBuilder.BuildHunks(currentText, selectedContent);
            if (hunks.Count == 0)
            {
                var same = new TextBlock { Text = "(identical to current document)", FontSize = 11.5 };
                same.Bind(TextBlock.ForegroundProperty, same.GetResourceObservable("Theme.MutedForeground"));
                diffPanel.Children.Add(same);
                return;
            }

            foreach (var h in hunks)
            {
                foreach (var rem in h.RemovedLines)
                {
                    var tb = new TextBlock { Text = $"- {rem}", FontFamily = FontFamily.Parse("JetBrains Mono, monospace"), FontSize = 11.5 };
                    tb.Bind(TextBlock.ForegroundProperty, tb.GetResourceObservable("Token.Diagnostic.Error"));
                    diffPanel.Children.Add(tb);
                }

                foreach (var add in h.AddedLines)
                {
                    var tb = new TextBlock { Text = $"+ {add}", FontFamily = FontFamily.Parse("JetBrains Mono, monospace"), FontSize = 11.5 };
                    tb.Bind(TextBlock.ForegroundProperty, tb.GetResourceObservable("Token.Syntax.String"));
                    diffPanel.Children.Add(tb);
                }
            }
        }

        if (snapshots.Count == 0)
        {
            listPanel.Children.Add(new TextBlock { Text = "No snapshots saved yet.", FontSize = 12, Classes = { "muted" } });
        }
        else
        {
            foreach (var entry in snapshots)
            {
                var btn = new Button
                {
                    Classes = { "ghost" },
                    Content = $"{entry.TimestampUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss} ({entry.SizeBytes} B)",
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Left,
                    VerticalContentAlignment = VerticalAlignment.Center
                };
                var captured = entry;
                btn.Click += async (_, _) => await LoadSnapshotAsync(captured);
                listPanel.Children.Add(btn);
            }

            await LoadSnapshotAsync(snapshots[0]);
        }

        var body = new Grid { ColumnDefinitions = ColumnDefinitions.Parse("230,12,*") };
        var leftCard = CreateCard(new ScrollViewer { Content = listPanel });
        var rightCard = CreateCard(new ScrollViewer { Content = diffPanel });
        Grid.SetColumn(leftCard, 0);
        Grid.SetColumn(rightCard, 2);
        body.Children.Add(leftCard);
        body.Children.Add(rightCard);

        var root = new Grid { RowDefinitions = RowDefinitions.Parse("*,Auto"), Margin = new Thickness(16) };
        var footer = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
            Margin = new Thickness(0, 12, 0, 0),
            Children = { closeBtn, restoreBtn }
        };
        Grid.SetRow(body, 0);
        Grid.SetRow(footer, 1);
        root.Children.Add(body);
        root.Children.Add(footer);
        dialog.Content = root;

        if (owner is not null)
        {
            await dialog.ShowDialog(owner);
        }

        return restoredContent;
    }

    private static Border CreateCard(Control child)
    {
        var card = new Border
        {
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10),
            Child = child
        };
        card.Bind(Border.BackgroundProperty, card.GetResourceObservable("Theme.Card"));
        card.Bind(Border.BorderBrushProperty, card.GetResourceObservable("Theme.Border"));
        return card;
    }
}
