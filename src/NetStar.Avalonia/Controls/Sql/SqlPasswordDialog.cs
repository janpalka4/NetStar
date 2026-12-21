using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace NetStar.Avalonia.Controls.Sql;

public sealed record SqlPasswordDialogResult(string Password, bool RememberInKeystore);

/// <summary>
/// Shadcn-themed modal dialog prompting for a missing SQL connection password
/// with an option to remember it securely in the OS keystore.
/// </summary>
public sealed class SqlPasswordDialog : Window
{
    public SqlPasswordDialog(string connectionName, string? errorMessage = null)
    {
        Title = string.IsNullOrWhiteSpace(errorMessage) ? "Enter Database Password" : "Authentication Failed";
        Width = 420;
        MinHeight = 230;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        this.Bind(BackgroundProperty, this.GetResourceObservable("Theme.Background"));

        var desc = new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(errorMessage)
                ? $"Password is required to connect to \"{connectionName}\"."
                : $"Login to \"{connectionName}\" failed. Enter a new password:",
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap
        };

        var passwordBox = new TextBox
        {
            PasswordChar = '•',
            Watermark = "Password",
            FontSize = 12
        };

        var rememberCheck = new CheckBox
        {
            Content = "Remember password in OS keystore",
            FontSize = 11.5,
            IsChecked = true
        };

        var cancelBtn = new Button
        {
            Content = "Cancel",
            Classes = { "secondary" },
            Padding = new Thickness(12, 6),
            FontSize = 12,
            VerticalContentAlignment = VerticalAlignment.Center,
            HorizontalContentAlignment = HorizontalAlignment.Center
        };
        cancelBtn.Click += (_, _) => Close(null);

        var connectBtn = new Button
        {
            Content = "Connect",
            Classes = { "primary" },
            Padding = new Thickness(14, 6),
            FontSize = 12,
            VerticalContentAlignment = VerticalAlignment.Center,
            HorizontalContentAlignment = HorizontalAlignment.Center
        };
        connectBtn.Click += (_, _) =>
            Close(new SqlPasswordDialogResult(passwordBox.Text ?? string.Empty, rememberCheck.IsChecked == true));

        passwordBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                Close(new SqlPasswordDialogResult(passwordBox.Text ?? string.Empty, rememberCheck.IsChecked == true));
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                Close(null);
                e.Handled = true;
            }
        };

        var footer = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
            Margin = new Thickness(0, 12, 0, 0),
            Children = { cancelBtn, connectBtn }
        };

        var body = new StackPanel { Spacing = 10 };
        body.Children.Add(desc);
        if (!string.IsNullOrWhiteSpace(errorMessage))
        {
            var errText = new TextBlock
            {
                Text = errorMessage,
                FontSize = 11,
                TextWrapping = TextWrapping.Wrap,
                MaxHeight = 64
            };
            errText.Bind(TextBlock.ForegroundProperty, errText.GetResourceObservable("Token.Diagnostic.Error"));
            body.Children.Add(errText);
        }
        body.Children.Add(passwordBox);
        body.Children.Add(rememberCheck);

        var root = new Grid { RowDefinitions = new RowDefinitions("*,Auto") };
        Grid.SetRow(body, 0);
        Grid.SetRow(footer, 1);
        root.Children.Add(body);
        root.Children.Add(footer);

        Content = new Border { Classes = { "card" }, Margin = new Thickness(16), Padding = new Thickness(18), Child = root };
        Opened += (_, _) => passwordBox.Focus();
    }
}
