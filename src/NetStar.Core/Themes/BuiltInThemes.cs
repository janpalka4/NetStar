using NetStar.Sdk;

namespace NetStar.Core.Themes;

public static class BuiltInThemes
{
    public const string DarkId = "netstar.dark-zinc";
    public const string LightId = "netstar.light-zinc";

    public static IReadOnlyDictionary<string, string> DefaultIcons { get; } =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["folder"] = "M 2,6 L 9,6 L 11,8 L 22,8 L 22,20 L 2,20 Z",
            ["folderOpen"] = "M 2,6 L 9,6 L 11,8 L 20,8 L 20,11 L 6,11 L 2,20 Z M 6,11 L 22,11 L 19,20 L 2,20 Z",
            ["file"] = "M 5,2 L 14,2 L 19,7 L 19,22 L 5,22 Z M 14,2 L 14,7 L 19,7",
            ["file.csharp"] = "M 5,2 L 14,2 L 19,7 L 19,22 L 5,22 Z M 14,2 L 14,7 L 19,7 M 10,12 L 8,14.5 L 10,17 M 14,12 L 16,14.5 L 14,17",
            ["file.json"] = "M 5,2 L 14,2 L 19,7 L 19,22 L 5,22 Z M 14,2 L 14,7 L 19,7 M 9,12 H 15 M 9,15 H 15 M 9,18 H 13",
            ["file.markdown"] = "M 5,2 L 14,2 L 19,7 L 19,22 L 5,22 Z M 14,2 L 14,7 L 19,7 M 8,17 V 12 L 11,15 L 14,12 V 17",
            ["file.project"] = "M 12,2 L 21,7 L 21,17 L 12,22 L 3,17 L 3,7 Z M 3,7 L 12,12 L 21,7 M 12,12 V 22",
            ["file.solution"] = "M 3,3 H 11 V 11 H 3 Z M 13,3 H 21 V 11 H 13 Z M 3,13 H 11 V 21 H 3 Z M 13,13 H 21 V 21 H 13 Z",
            ["file.config"] = "M 5,2 L 14,2 L 19,7 L 19,22 L 5,22 Z M 14,2 L 14,7 L 19,7 M 8,12 H 16 M 8,15 H 16 M 8,18 H 14"
        };

    public static ThemeDefinition Dark { get; } = new(
        Id: DarkId,
        Name: "Dark Zinc",
        Base: "dark",
        Colors: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["background"] = "#09090B",
            ["foreground"] = "#FAFAFA",
            ["card"] = "#0F0F12",
            ["cardForeground"] = "#FAFAFA",
            ["popover"] = "#0F0F12",
            ["popoverForeground"] = "#FAFAFA",
            ["primary"] = "#FAFAFA",
            ["primaryForeground"] = "#18181B",
            ["secondary"] = "#27272A",
            ["secondaryForeground"] = "#FAFAFA",
            ["muted"] = "#18181B",
            ["mutedForeground"] = "#A1A1AA",
            ["accent"] = "#27272A",
            ["accentForeground"] = "#FAFAFA",
            ["destructive"] = "#7F1D1D",
            ["destructiveForeground"] = "#FAFAFA",
            ["border"] = "#27272A",
            ["input"] = "#27272A",
            ["ring"] = "#D4D4D8"
        },
        Editor: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["background"] = "#09090B",
            ["foreground"] = "#E4E4E7",
            ["lineHighlight"] = "#18181B",
            ["selection"] = "#27272A",
            ["gutterForeground"] = "#71717A",
            ["cursor"] = "#FAFAFA"
        },
        Tokens: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["syntax.keyword"] = "#C084FC",
            ["syntax.type"] = "#60A5FA",
            ["syntax.method"] = "#FACC15",
            ["syntax.string"] = "#4ADE80",
            ["syntax.number"] = "#FB923C",
            ["syntax.comment"] = "#71717A",
            ["syntax.tag"] = "#F472B6",
            ["syntax.attribute"] = "#38BDF8",
            ["syntax.property"] = "#93C5FD",
            ["syntax.operator"] = "#E879F9",
            ["syntax.punctuation"] = "#A1A1AA",
            ["syntax.rainbow0"] = "#F87171",
            ["syntax.rainbow1"] = "#FB923C",
            ["syntax.rainbow2"] = "#FACC15",
            ["syntax.rainbow3"] = "#4ADE80",
            ["syntax.rainbow4"] = "#38BDF8",
            ["syntax.rainbow5"] = "#818CF8",
            ["syntax.rainbow6"] = "#E879F9",
            ["diagnostic.error"] = "#EF4444",
            ["diagnostic.warning"] = "#F59E0B",
            ["diagnostic.info"] = "#38BDF8",
            ["icon.folder"] = "#A1A1AA",
            ["icon.folderOpen"] = "#FAFAFA",
            ["icon.file"] = "#A1A1AA",
            ["icon.file.csharp"] = "#C084FC",
            ["icon.file.json"] = "#FACC15",
            ["icon.file.markdown"] = "#38BDF8",
            ["icon.file.project"] = "#60A5FA",
            ["icon.file.solution"] = "#818CF8",
            ["icon.file.config"] = "#FB923C"
        },
        Icons: DefaultIcons);

    public static ThemeDefinition Light { get; } = new(
        Id: LightId,
        Name: "Light Zinc",
        Base: "light",
        Colors: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["background"] = "#FFFFFF",
            ["foreground"] = "#09090B",
            ["card"] = "#FFFFFF",
            ["cardForeground"] = "#09090B",
            ["popover"] = "#FFFFFF",
            ["popoverForeground"] = "#09090B",
            ["primary"] = "#18181B",
            ["primaryForeground"] = "#FAFAFA",
            ["secondary"] = "#F4F4F5",
            ["secondaryForeground"] = "#18181B",
            ["muted"] = "#F4F4F5",
            ["mutedForeground"] = "#71717A",
            ["accent"] = "#F4F4F5",
            ["accentForeground"] = "#18181B",
            ["destructive"] = "#EF4444",
            ["destructiveForeground"] = "#FAFAFA",
            ["border"] = "#E4E4E7",
            ["input"] = "#E4E4E7",
            ["ring"] = "#18181B"
        },
        Editor: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["background"] = "#FFFFFF",
            ["foreground"] = "#18181B",
            ["lineHighlight"] = "#F4F4F5",
            ["selection"] = "#E4E4E7",
            ["gutterForeground"] = "#A1A1AA",
            ["cursor"] = "#18181B"
        },
        Tokens: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["syntax.keyword"] = "#7C3AED",
            ["syntax.type"] = "#2563EB",
            ["syntax.method"] = "#CA8A04",
            ["syntax.string"] = "#16A34A",
            ["syntax.number"] = "#EA580C",
            ["syntax.comment"] = "#71717A",
            ["syntax.tag"] = "#DB2777",
            ["syntax.attribute"] = "#0284C7",
            ["syntax.property"] = "#1D4ED8",
            ["syntax.operator"] = "#9333EA",
            ["syntax.punctuation"] = "#52525B",
            ["syntax.rainbow0"] = "#DC2626",
            ["syntax.rainbow1"] = "#EA580C",
            ["syntax.rainbow2"] = "#A16207",
            ["syntax.rainbow3"] = "#15803D",
            ["syntax.rainbow4"] = "#0369A1",
            ["syntax.rainbow5"] = "#4338CA",
            ["syntax.rainbow6"] = "#A21CAF",
            ["diagnostic.error"] = "#DC2626",
            ["diagnostic.warning"] = "#D97706",
            ["diagnostic.info"] = "#0284C7",
            ["icon.folder"] = "#71717A",
            ["icon.folderOpen"] = "#18181B",
            ["icon.file"] = "#71717A",
            ["icon.file.csharp"] = "#7C3AED",
            ["icon.file.json"] = "#CA8A04",
            ["icon.file.markdown"] = "#0284C7",
            ["icon.file.project"] = "#2563EB",
            ["icon.file.solution"] = "#4F46E5",
            ["icon.file.config"] = "#EA580C"
        },
        Icons: DefaultIcons);

    public static ThemeDefinition GetBase(string? baseName) =>
        string.Equals(baseName, "light", StringComparison.OrdinalIgnoreCase) ? Light : Dark;
}
