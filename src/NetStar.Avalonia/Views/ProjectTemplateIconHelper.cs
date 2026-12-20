using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using NetStar.Sdk;

namespace NetStar.Avalonia.Views;

/// <summary>
/// Maps project/solution templates to theme-aware vector icons based on type, short name, and tags.
/// </summary>
internal static class ProjectTemplateIconHelper
{
    public const string IconSolution = "M12 2L2 7l10 5 10-5-10-5z M2 17l10 5 10-5 M2 12l10 5 10-5";
    public const string IconConsole = "M4 17l6-6-6-6 M12 19h8";
    public const string IconWeb = "M12 2a10 10 0 1 0 0 20 10 10 0 0 0 0-20z M2 12h20 M12 2a15.3 15.3 0 0 1 4 10 15.3 15.3 0 0 1-4 10 15.3 15.3 0 0 1-4-10 15.3 15.3 0 0 1 4-10z";
    public const string IconApi = "M8 6h13 M8 12h13 M8 18h13 M3 6h.01 M3 12h.01 M3 18h.01";
    public const string IconBlazor = "M13 2L3 14h9l-1 8 10-12h-9l1-8z";
    public const string IconLibrary = "M21 16V8a2 2 0 0 0-1-1.73l-7-4a2 2 0 0 0-2 0l-7 4A2 2 0 0 0 3 8v8a2 2 0 0 0 1 1.73l7 4a2 2 0 0 0 2 0l7-4A2 2 0 0 0 21 16z M3.27 6.96L12 12.01l8.73-5.05 M12 22.08V12";
    public const string IconTest = "M9 3h6 M10 3v6.5L5 18a2 2 0 0 0 1.7 3h10.6a2 2 0 0 0 1.7-3l-5-8.5V3 M7 15h10";
    public const string IconWorker = "M12 15a3 3 0 1 0 0-6 3 3 0 0 0 0 6z M19.4 15a1.65 1.65 0 0 0 .33 1.82l.06.06a2 2 0 1 1-2.83 2.83l-.06-.06a1.65 1.65 0 0 0-1.82-.33 1.65 1.65 0 0 0-1 1.51V21a2 2 0 1 1-4 0v-.09a1.65 1.65 0 0 0-1-1.51 1.65 1.65 0 0 0-1.82.33l-.06.06a2 2 0 1 1-2.83-2.83l.06-.06a1.65 1.65 0 0 0 .33-1.82 1.65 1.65 0 0 0-1.51-1H3a2 2 0 1 1 0-4h.09a1.65 1.65 0 0 0 1.51-1 1.65 1.65 0 0 0-.33-1.82l-.06-.06a2 2 0 1 1 2.83-2.83l.06.06a1.65 1.65 0 0 0 1.82.33H9a1.65 1.65 0 0 0 1-1.51V3a2 2 0 1 1 4 0v.09a1.65 1.65 0 0 0 1 1.51 1.65 1.65 0 0 0 1.82-.33l.06-.06a2 2 0 1 1 2.83 2.83l-.06.06a1.65 1.65 0 0 0-.33 1.82V9c0 .66.26 1.3.73 1.77.47.47 1.11.73 1.77.73H21a2 2 0 1 1 0 4h-.09a1.65 1.65 0 0 0-1.51 1z";
    public const string IconProject = "M14 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V8z M14 2v6h6 M10 13l-2 2 2 2 M14 13l2 2-2 2";

    public static (string PathData, string ColorResourceKey) Resolve(ProjectTemplateInfo template)
    {
        var shortName = template.ShortName.ToLowerInvariant();
        var hasTag = (string tag) => template.Tags.Any(t => string.Equals(t, tag, StringComparison.OrdinalIgnoreCase));

        if (template.IsSolution || shortName is "sln" or "slnf" or "solution")
        {
            return (IconSolution, "Token.Syntax.Type");
        }

        if (shortName == "console" || hasTag("Console"))
        {
            return (IconConsole, "Token.Syntax.String");
        }

        if (shortName.Contains("test", StringComparison.Ordinal) ||
            shortName is "xunit" or "nunit" or "mstest" ||
            hasTag("Test"))
        {
            return (IconTest, "Token.Syntax.Method");
        }

        if (shortName.Contains("blazor", StringComparison.Ordinal) || hasTag("Blazor"))
        {
            return (IconBlazor, "Token.Syntax.Keyword");
        }

        if (shortName.Contains("webapi", StringComparison.Ordinal) ||
            shortName is "grpc" or "mcpserver" ||
            hasTag("Web API") ||
            hasTag("gRPC") ||
            hasTag("MCP"))
        {
            return (IconApi, "Token.Syntax.Number");
        }

        if (shortName is "classlib" or "razorclasslib" || hasTag("Library"))
        {
            return (IconLibrary, "Token.Syntax.Keyword");
        }

        if (shortName is "worker" || hasTag("Worker"))
        {
            return (IconWorker, "Token.Syntax.Number");
        }

        if (shortName is "web" or "mvc" or "webapp" or "razor" || hasTag("Web"))
        {
            return (IconWeb, "Token.Syntax.Type");
        }

        return (IconProject, "Theme.MutedForeground");
    }

    public static Border CreateIconBadge(ProjectTemplateInfo template, double badgeSize = 32, double iconSize = 16)
    {
        var (pathData, colorKey) = Resolve(template);
        var strokeBrush = Application.Current?.FindResource(colorKey) as IBrush
                          ?? Application.Current?.FindResource("Theme.Foreground") as IBrush;

        var path = new global::Avalonia.Controls.Shapes.Path
        {
            Data = StreamGeometry.Parse(pathData),
            Stroke = strokeBrush,
            StrokeThickness = 1.8,
            StrokeLineCap = PenLineCap.Round,
            StrokeJoin = PenLineJoin.Round,
            Fill = null
        };

        var canvas = new Canvas
        {
            Width = 24,
            Height = 24,
            Children = { path }
        };

        return new Border
        {
            Width = badgeSize,
            Height = badgeSize,
            CornerRadius = new CornerRadius(6),
            Background = Application.Current?.FindResource("Theme.Secondary") as IBrush,
            BorderBrush = Application.Current?.FindResource("Theme.Border") as IBrush,
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new Viewbox
            {
                Width = iconSize,
                Height = iconSize,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Child = canvas
            }
        };
    }
}
