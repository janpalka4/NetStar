using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using NetStar.Core.Sql;

namespace NetStar.Avalonia.Controls.Sql;

/// <summary>
/// Safe Mode confirmation dialog displayed before executing potentially destructive SQL statements
/// (e.g. <c>UPDATE</c> / <c>DELETE</c> without <c>WHERE</c>, <c>TRUNCATE</c>, or <c>DROP TABLE</c>).
/// </summary>
public sealed class SqlSafeModeDialog : Window
{
    public SqlSafeModeDialog(SqlSafetyReport report)
    {
        Title = "Safe Mode — Confirm SQL Execution";
        Width = 480;
        Height = 320;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        this.Bind(BackgroundProperty, this.GetResourceObservable("Theme.Background"));

        var issuesStack = new StackPanel { Spacing = 8 };
        var heading = new TextBlock { Text = "⚠ Potentially destructive SQL detected", FontSize = 14, FontWeight = FontWeight.SemiBold };
        heading.Bind(TextBlock.ForegroundProperty, heading.GetResourceObservable("Token.Diagnostic.Warning"));
        issuesStack.Children.Add(heading);

        foreach (var issue in report.Issues)
        {
            var card = new Border
            {
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(10, 8),
                Child = new StackPanel
                {
                    Spacing = 4,
                    Children =
                    {
                        new TextBlock { Text = issue.Message, FontSize = 12, TextWrapping = TextWrapping.Wrap },
                        new TextBlock { Text = issue.StatementPreview, Classes = { "muted" }, FontSize = 11, FontFamily = new FontFamily("monospace"), TextWrapping = TextWrapping.Wrap }
                    }
                }
            };
            card.Bind(Border.BorderBrushProperty, card.GetResourceObservable("Theme.Border"));
            card.Bind(Border.BackgroundProperty, card.GetResourceObservable("Theme.Card"));
            issuesStack.Children.Add(card);
        }

        var cancelBtn = new Button { Content = "Cancel", Classes = { "secondary" }, Padding = new Thickness(12, 6), FontSize = 12 };
        cancelBtn.Click += (_, _) => Close(false);

        var executeBtn = new Button { Content = "Execute Anyway", Classes = { "primary" }, Padding = new Thickness(12, 6), FontSize = 12 };
        executeBtn.Click += (_, _) => Close(true);

        var footer = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
            Margin = new Thickness(0, 12, 0, 0),
            Children = { cancelBtn, executeBtn }
        };

        var root = new Grid { RowDefinitions = new RowDefinitions("*,Auto") };
        var scroller = new ScrollViewer { Content = issuesStack };
        Grid.SetRow(scroller, 0);
        Grid.SetRow(footer, 1);
        root.Children.Add(scroller);
        root.Children.Add(footer);

        Content = new Border { Classes = { "card" }, Margin = new Thickness(16), Padding = new Thickness(18), Child = root };
    }
}
