using Avalonia;
using NetStar.Avalonia;
using NetStar.Core.Diagnostics;

namespace NetStar.Desktop;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        CrashLogger.InstallGlobalHandlers();
        try
        {
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        catch (Exception ex)
        {
            CrashLogger.WriteCrashReport("Program.Main", ex, isTerminating: true);
            throw;
        }
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
