using Avalonia.Controls;
using NetStar.Avalonia.Localization;
using NetStar.Core;
using NetStar.Core.Plugins;

namespace NetStar.Avalonia.Views;

public partial class SplashWindow : Window
{
    public SplashWindow()
    {
        InitializeComponent();
        SubtitleText.Text = $"{Loc.Get("splash.subtitle")} · v{AppVersion.Current}";
        InitializingText.Text = Loc.Get("splash.initializing");
        StatusText.Text = Loc.Get("splash.starting");
    }

    public void UpdateProgress(PluginLoadProgress progress)
    {
        StatusText.Text = progress.Message;
        if (progress.Total > 0)
        {
            LoadProgressBar.IsIndeterminate = false;
            LoadProgressBar.Value = Math.Clamp((double)progress.Current / progress.Total * 100.0, 0, 100);
        }
        else
        {
            LoadProgressBar.IsIndeterminate = true;
        }
    }

    public void SetStatus(string message, double? percent = null)
    {
        StatusText.Text = message;
        if (percent.HasValue)
        {
            LoadProgressBar.IsIndeterminate = false;
            LoadProgressBar.Value = Math.Clamp(percent.Value, 0, 100);
        }
        else
        {
            LoadProgressBar.IsIndeterminate = true;
        }
    }
}
