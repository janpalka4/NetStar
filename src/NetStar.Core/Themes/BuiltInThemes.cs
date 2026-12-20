using NetStar.Sdk;

namespace NetStar.Core.Themes;

public static class BuiltInThemes
{
    public const string DarkId = "netstar.dark-zinc";
    public const string LightId = "netstar.light-zinc";
    public const string CatppuccinMochaId = "netstar.catppuccin-mocha";
    public const string CatppuccinLatteId = "netstar.catppuccin-latte";
    public const string DraculaId = "netstar.dracula";
    public const string TokyoNightId = "netstar.tokyo-night";
    public const string NordId = "netstar.nord";
    public const string GruvboxDarkId = "netstar.gruvbox-dark";
    public const string HackermanId = "netstar.hackerman";
    public const string MatrixId = "netstar.matrix";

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

    public static ThemeDefinition CatppuccinMocha { get; } = new(
        Id: CatppuccinMochaId,
        Name: "Catppuccin Mocha",
        Base: "dark",
        Colors: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["background"] = "#1E1E2E",
            ["foreground"] = "#CDD6F4",
            ["card"] = "#181825",
            ["cardForeground"] = "#CDD6F4",
            ["popover"] = "#181825",
            ["popoverForeground"] = "#CDD6F4",
            ["primary"] = "#CBA6F7",
            ["primaryForeground"] = "#11111B",
            ["secondary"] = "#313244",
            ["secondaryForeground"] = "#CDD6F4",
            ["muted"] = "#181825",
            ["mutedForeground"] = "#A6ADC8",
            ["accent"] = "#313244",
            ["accentForeground"] = "#CDD6F4",
            ["destructive"] = "#F38BA8",
            ["destructiveForeground"] = "#11111B",
            ["border"] = "#313244",
            ["input"] = "#313244",
            ["ring"] = "#B4BEFE"
        },
        Editor: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["background"] = "#1E1E2E",
            ["foreground"] = "#CDD6F4",
            ["lineHighlight"] = "#26263A",
            ["selection"] = "#45475A",
            ["gutterForeground"] = "#6C7086",
            ["cursor"] = "#F5E0DC"
        },
        Tokens: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["syntax.keyword"] = "#CBA6F7",
            ["syntax.type"] = "#89B4FA",
            ["syntax.method"] = "#F9E2AF",
            ["syntax.string"] = "#A6E3A1",
            ["syntax.number"] = "#FAB387",
            ["syntax.comment"] = "#6C7086",
            ["syntax.tag"] = "#F5C2E7",
            ["syntax.attribute"] = "#89DCEB",
            ["syntax.property"] = "#B4BEFE",
            ["syntax.operator"] = "#94E2D5",
            ["syntax.punctuation"] = "#9399B2",
            ["syntax.rainbow0"] = "#F38BA8",
            ["syntax.rainbow1"] = "#FAB387",
            ["syntax.rainbow2"] = "#F9E2AF",
            ["syntax.rainbow3"] = "#A6E3A1",
            ["syntax.rainbow4"] = "#89DCEB",
            ["syntax.rainbow5"] = "#89B4FA",
            ["syntax.rainbow6"] = "#CBA6F7",
            ["diagnostic.error"] = "#F38BA8",
            ["diagnostic.warning"] = "#F9E2AF",
            ["diagnostic.info"] = "#89DCEB",
            ["icon.folder"] = "#A6ADC8",
            ["icon.folderOpen"] = "#CDD6F4",
            ["icon.file"] = "#A6ADC8",
            ["icon.file.csharp"] = "#CBA6F7",
            ["icon.file.json"] = "#F9E2AF",
            ["icon.file.markdown"] = "#89DCEB",
            ["icon.file.project"] = "#89B4FA",
            ["icon.file.solution"] = "#B4BEFE",
            ["icon.file.config"] = "#FAB387"
        },
        Icons: DefaultIcons);

    public static ThemeDefinition CatppuccinLatte { get; } = new(
        Id: CatppuccinLatteId,
        Name: "Catppuccin Latte",
        Base: "light",
        Colors: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["background"] = "#EFF1F5",
            ["foreground"] = "#4C4F69",
            ["card"] = "#E6E9EF",
            ["cardForeground"] = "#4C4F69",
            ["popover"] = "#E6E9EF",
            ["popoverForeground"] = "#4C4F69",
            ["primary"] = "#8839EF",
            ["primaryForeground"] = "#EFF1F5",
            ["secondary"] = "#CCD0DA",
            ["secondaryForeground"] = "#4C4F69",
            ["muted"] = "#E6E9EF",
            ["mutedForeground"] = "#6C6F85",
            ["accent"] = "#CCD0DA",
            ["accentForeground"] = "#4C4F69",
            ["destructive"] = "#D20F39",
            ["destructiveForeground"] = "#EFF1F5",
            ["border"] = "#BCC0CC",
            ["input"] = "#CCD0DA",
            ["ring"] = "#7287FD"
        },
        Editor: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["background"] = "#EFF1F5",
            ["foreground"] = "#4C4F69",
            ["lineHighlight"] = "#E6E9EF",
            ["selection"] = "#CCD0DA",
            ["gutterForeground"] = "#9CA0B0",
            ["cursor"] = "#DC8A78"
        },
        Tokens: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["syntax.keyword"] = "#8839EF",
            ["syntax.type"] = "#1E66F5",
            ["syntax.method"] = "#DF8E1D",
            ["syntax.string"] = "#40A02B",
            ["syntax.number"] = "#FE640B",
            ["syntax.comment"] = "#9CA0B0",
            ["syntax.tag"] = "#EA76CB",
            ["syntax.attribute"] = "#04A5E5",
            ["syntax.property"] = "#7287FD",
            ["syntax.operator"] = "#179299",
            ["syntax.punctuation"] = "#6C6F85",
            ["syntax.rainbow0"] = "#D20F39",
            ["syntax.rainbow1"] = "#FE640B",
            ["syntax.rainbow2"] = "#DF8E1D",
            ["syntax.rainbow3"] = "#40A02B",
            ["syntax.rainbow4"] = "#04A5E5",
            ["syntax.rainbow5"] = "#1E66F5",
            ["syntax.rainbow6"] = "#8839EF",
            ["diagnostic.error"] = "#D20F39",
            ["diagnostic.warning"] = "#DF8E1D",
            ["diagnostic.info"] = "#04A5E5",
            ["icon.folder"] = "#6C6F85",
            ["icon.folderOpen"] = "#4C4F69",
            ["icon.file"] = "#6C6F85",
            ["icon.file.csharp"] = "#8839EF",
            ["icon.file.json"] = "#DF8E1D",
            ["icon.file.markdown"] = "#04A5E5",
            ["icon.file.project"] = "#1E66F5",
            ["icon.file.solution"] = "#7287FD",
            ["icon.file.config"] = "#FE640B"
        },
        Icons: DefaultIcons);

    public static ThemeDefinition Dracula { get; } = new(
        Id: DraculaId,
        Name: "Dracula",
        Base: "dark",
        Colors: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["background"] = "#282A36",
            ["foreground"] = "#F8F8F2",
            ["card"] = "#21222C",
            ["cardForeground"] = "#F8F8F2",
            ["popover"] = "#21222C",
            ["popoverForeground"] = "#F8F8F2",
            ["primary"] = "#BD93F9",
            ["primaryForeground"] = "#191A21",
            ["secondary"] = "#44475A",
            ["secondaryForeground"] = "#F8F8F2",
            ["muted"] = "#21222C",
            ["mutedForeground"] = "#B4B9D6",
            ["accent"] = "#44475A",
            ["accentForeground"] = "#F8F8F2",
            ["destructive"] = "#FF5555",
            ["destructiveForeground"] = "#191A21",
            ["border"] = "#44475A",
            ["input"] = "#44475A",
            ["ring"] = "#FF79C6"
        },
        Editor: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["background"] = "#282A36",
            ["foreground"] = "#F8F8F2",
            ["lineHighlight"] = "#343746",
            ["selection"] = "#44475A",
            ["gutterForeground"] = "#6272A4",
            ["cursor"] = "#F8F8F2"
        },
        Tokens: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["syntax.keyword"] = "#FF79C6",
            ["syntax.type"] = "#8BE9FD",
            ["syntax.method"] = "#50FA7B",
            ["syntax.string"] = "#F1FA8C",
            ["syntax.number"] = "#BD93F9",
            ["syntax.comment"] = "#6272A4",
            ["syntax.tag"] = "#FF79C6",
            ["syntax.attribute"] = "#50FA7B",
            ["syntax.property"] = "#8BE9FD",
            ["syntax.operator"] = "#FF79C6",
            ["syntax.punctuation"] = "#F8F8F2",
            ["syntax.rainbow0"] = "#FF5555",
            ["syntax.rainbow1"] = "#FFB86C",
            ["syntax.rainbow2"] = "#F1FA8C",
            ["syntax.rainbow3"] = "#50FA7B",
            ["syntax.rainbow4"] = "#8BE9FD",
            ["syntax.rainbow5"] = "#BD93F9",
            ["syntax.rainbow6"] = "#FF79C6",
            ["diagnostic.error"] = "#FF5555",
            ["diagnostic.warning"] = "#FFB86C",
            ["diagnostic.info"] = "#8BE9FD",
            ["icon.folder"] = "#B4B9D6",
            ["icon.folderOpen"] = "#F8F8F2",
            ["icon.file"] = "#B4B9D6",
            ["icon.file.csharp"] = "#BD93F9",
            ["icon.file.json"] = "#F1FA8C",
            ["icon.file.markdown"] = "#8BE9FD",
            ["icon.file.project"] = "#50FA7B",
            ["icon.file.solution"] = "#FF79C6",
            ["icon.file.config"] = "#FFB86C"
        },
        Icons: DefaultIcons);

    public static ThemeDefinition TokyoNight { get; } = new(
        Id: TokyoNightId,
        Name: "Tokyo Night",
        Base: "dark",
        Colors: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["background"] = "#1A1B26",
            ["foreground"] = "#C0CAF5",
            ["card"] = "#16161E",
            ["cardForeground"] = "#C0CAF5",
            ["popover"] = "#16161E",
            ["popoverForeground"] = "#C0CAF5",
            ["primary"] = "#7AA2F7",
            ["primaryForeground"] = "#15161E",
            ["secondary"] = "#292E42",
            ["secondaryForeground"] = "#C0CAF5",
            ["muted"] = "#16161E",
            ["mutedForeground"] = "#9AA5CE",
            ["accent"] = "#292E42",
            ["accentForeground"] = "#C0CAF5",
            ["destructive"] = "#F7768E",
            ["destructiveForeground"] = "#15161E",
            ["border"] = "#292E42",
            ["input"] = "#292E42",
            ["ring"] = "#BB9AF7"
        },
        Editor: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["background"] = "#1A1B26",
            ["foreground"] = "#C0CAF5",
            ["lineHighlight"] = "#24283B",
            ["selection"] = "#33467C",
            ["gutterForeground"] = "#565F89",
            ["cursor"] = "#C0CAF5"
        },
        Tokens: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["syntax.keyword"] = "#BB9AF7",
            ["syntax.type"] = "#2AC3DE",
            ["syntax.method"] = "#7AA2F7",
            ["syntax.string"] = "#9ECE6A",
            ["syntax.number"] = "#FF9E64",
            ["syntax.comment"] = "#565F89",
            ["syntax.tag"] = "#F7768E",
            ["syntax.attribute"] = "#E0AF68",
            ["syntax.property"] = "#73DACA",
            ["syntax.operator"] = "#89DDFF",
            ["syntax.punctuation"] = "#9AA5CE",
            ["syntax.rainbow0"] = "#F7768E",
            ["syntax.rainbow1"] = "#FF9E64",
            ["syntax.rainbow2"] = "#E0AF68",
            ["syntax.rainbow3"] = "#9ECE6A",
            ["syntax.rainbow4"] = "#7DCFFF",
            ["syntax.rainbow5"] = "#7AA2F7",
            ["syntax.rainbow6"] = "#BB9AF7",
            ["diagnostic.error"] = "#F7768E",
            ["diagnostic.warning"] = "#E0AF68",
            ["diagnostic.info"] = "#7DCFFF",
            ["icon.folder"] = "#9AA5CE",
            ["icon.folderOpen"] = "#C0CAF5",
            ["icon.file"] = "#9AA5CE",
            ["icon.file.csharp"] = "#BB9AF7",
            ["icon.file.json"] = "#E0AF68",
            ["icon.file.markdown"] = "#7DCFFF",
            ["icon.file.project"] = "#7AA2F7",
            ["icon.file.solution"] = "#2AC3DE",
            ["icon.file.config"] = "#FF9E64"
        },
        Icons: DefaultIcons);

    public static ThemeDefinition Nord { get; } = new(
        Id: NordId,
        Name: "Nord",
        Base: "dark",
        Colors: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["background"] = "#2E3440",
            ["foreground"] = "#ECEFF4",
            ["card"] = "#272C36",
            ["cardForeground"] = "#ECEFF4",
            ["popover"] = "#272C36",
            ["popoverForeground"] = "#ECEFF4",
            ["primary"] = "#88C0D0",
            ["primaryForeground"] = "#242933",
            ["secondary"] = "#3B4252",
            ["secondaryForeground"] = "#ECEFF4",
            ["muted"] = "#272C36",
            ["mutedForeground"] = "#D8DEE9",
            ["accent"] = "#434C5E",
            ["accentForeground"] = "#ECEFF4",
            ["destructive"] = "#BF616A",
            ["destructiveForeground"] = "#ECEFF4",
            ["border"] = "#3B4252",
            ["input"] = "#3B4252",
            ["ring"] = "#81A1C1"
        },
        Editor: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["background"] = "#2E3440",
            ["foreground"] = "#ECEFF4",
            ["lineHighlight"] = "#3B4252",
            ["selection"] = "#434C5E",
            ["gutterForeground"] = "#616E88",
            ["cursor"] = "#ECEFF4"
        },
        Tokens: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["syntax.keyword"] = "#81A1C1",
            ["syntax.type"] = "#8FBCBB",
            ["syntax.method"] = "#88C0D0",
            ["syntax.string"] = "#A3BE8C",
            ["syntax.number"] = "#B48EAD",
            ["syntax.comment"] = "#616E88",
            ["syntax.tag"] = "#81A1C1",
            ["syntax.attribute"] = "#8FBCBB",
            ["syntax.property"] = "#D8DEE9",
            ["syntax.operator"] = "#81A1C1",
            ["syntax.punctuation"] = "#D8DEE9",
            ["syntax.rainbow0"] = "#BF616A",
            ["syntax.rainbow1"] = "#D08770",
            ["syntax.rainbow2"] = "#EBCB8B",
            ["syntax.rainbow3"] = "#A3BE8C",
            ["syntax.rainbow4"] = "#88C0D0",
            ["syntax.rainbow5"] = "#81A1C1",
            ["syntax.rainbow6"] = "#B48EAD",
            ["diagnostic.error"] = "#BF616A",
            ["diagnostic.warning"] = "#EBCB8B",
            ["diagnostic.info"] = "#88C0D0",
            ["icon.folder"] = "#D8DEE9",
            ["icon.folderOpen"] = "#ECEFF4",
            ["icon.file"] = "#D8DEE9",
            ["icon.file.csharp"] = "#88C0D0",
            ["icon.file.json"] = "#EBCB8B",
            ["icon.file.markdown"] = "#8FBCBB",
            ["icon.file.project"] = "#81A1C1",
            ["icon.file.solution"] = "#B48EAD",
            ["icon.file.config"] = "#D08770"
        },
        Icons: DefaultIcons);

    public static ThemeDefinition GruvboxDark { get; } = new(
        Id: GruvboxDarkId,
        Name: "Gruvbox Dark",
        Base: "dark",
        Colors: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["background"] = "#282828",
            ["foreground"] = "#EBDBB2",
            ["card"] = "#1D2021",
            ["cardForeground"] = "#EBDBB2",
            ["popover"] = "#1D2021",
            ["popoverForeground"] = "#EBDBB2",
            ["primary"] = "#FABD2F",
            ["primaryForeground"] = "#1D2021",
            ["secondary"] = "#3C3836",
            ["secondaryForeground"] = "#EBDBB2",
            ["muted"] = "#1D2021",
            ["mutedForeground"] = "#BDAE93",
            ["accent"] = "#3C3836",
            ["accentForeground"] = "#EBDBB2",
            ["destructive"] = "#FB4934",
            ["destructiveForeground"] = "#1D2021",
            ["border"] = "#3C3836",
            ["input"] = "#3C3836",
            ["ring"] = "#D79921"
        },
        Editor: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["background"] = "#282828",
            ["foreground"] = "#EBDBB2",
            ["lineHighlight"] = "#32302F",
            ["selection"] = "#504945",
            ["gutterForeground"] = "#7C6F64",
            ["cursor"] = "#EBDBB2"
        },
        Tokens: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["syntax.keyword"] = "#FB4934",
            ["syntax.type"] = "#FABD2F",
            ["syntax.method"] = "#B8BB26",
            ["syntax.string"] = "#B8BB26",
            ["syntax.number"] = "#D3869B",
            ["syntax.comment"] = "#928374",
            ["syntax.tag"] = "#FB4934",
            ["syntax.attribute"] = "#8EC07C",
            ["syntax.property"] = "#83A598",
            ["syntax.operator"] = "#FE8019",
            ["syntax.punctuation"] = "#BDAE93",
            ["syntax.rainbow0"] = "#FB4934",
            ["syntax.rainbow1"] = "#FE8019",
            ["syntax.rainbow2"] = "#FABD2F",
            ["syntax.rainbow3"] = "#B8BB26",
            ["syntax.rainbow4"] = "#8EC07C",
            ["syntax.rainbow5"] = "#83A598",
            ["syntax.rainbow6"] = "#D3869B",
            ["diagnostic.error"] = "#FB4934",
            ["diagnostic.warning"] = "#FABD2F",
            ["diagnostic.info"] = "#83A598",
            ["icon.folder"] = "#BDAE93",
            ["icon.folderOpen"] = "#EBDBB2",
            ["icon.file"] = "#BDAE93",
            ["icon.file.csharp"] = "#D3869B",
            ["icon.file.json"] = "#FABD2F",
            ["icon.file.markdown"] = "#83A598",
            ["icon.file.project"] = "#8EC07C",
            ["icon.file.solution"] = "#FE8019",
            ["icon.file.config"] = "#B8BB26"
        },
        Icons: DefaultIcons);

    public static ThemeDefinition Hackerman { get; } = new(
        Id: HackermanId,
        Name: "Hackerman",
        Base: "dark",
        Colors: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["background"] = "#0B0C16",
            ["foreground"] = "#DDF7FF",
            ["card"] = "#07080F",
            ["cardForeground"] = "#DDF7FF",
            ["popover"] = "#07080F",
            ["popoverForeground"] = "#DDF7FF",
            ["primary"] = "#50F872",
            ["primaryForeground"] = "#07080F",
            ["secondary"] = "#171A2E",
            ["secondaryForeground"] = "#DDF7FF",
            ["muted"] = "#07080F",
            ["mutedForeground"] = "#7E93AD",
            ["accent"] = "#1E223D",
            ["accentForeground"] = "#DDF7FF",
            ["destructive"] = "#FF3E88",
            ["destructiveForeground"] = "#07080F",
            ["border"] = "#1F2640",
            ["input"] = "#171A2E",
            ["ring"] = "#4FE8FF"
        },
        Editor: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["background"] = "#0B0C16",
            ["foreground"] = "#DDF7FF",
            ["lineHighlight"] = "#12162A",
            ["selection"] = "#1E2A4A",
            ["gutterForeground"] = "#4E5F7A",
            ["cursor"] = "#50F872"
        },
        Tokens: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["syntax.keyword"] = "#4FE8FF",
            ["syntax.type"] = "#7CF8FF",
            ["syntax.method"] = "#50F872",
            ["syntax.string"] = "#A6FF96",
            ["syntax.number"] = "#FF89D6",
            ["syntax.comment"] = "#556882",
            ["syntax.tag"] = "#FF3E88",
            ["syntax.attribute"] = "#4FE8FF",
            ["syntax.property"] = "#89DDFF",
            ["syntax.operator"] = "#50F872",
            ["syntax.punctuation"] = "#7E93AD",
            ["syntax.rainbow0"] = "#FF3E88",
            ["syntax.rainbow1"] = "#FF9E64",
            ["syntax.rainbow2"] = "#F7FF64",
            ["syntax.rainbow3"] = "#50F872",
            ["syntax.rainbow4"] = "#4FE8FF",
            ["syntax.rainbow5"] = "#82A2FF",
            ["syntax.rainbow6"] = "#C87CFF",
            ["diagnostic.error"] = "#FF3E88",
            ["diagnostic.warning"] = "#F7FF64",
            ["diagnostic.info"] = "#4FE8FF",
            ["icon.folder"] = "#7E93AD",
            ["icon.folderOpen"] = "#50F872",
            ["icon.file"] = "#7E93AD",
            ["icon.file.csharp"] = "#50F872",
            ["icon.file.json"] = "#F7FF64",
            ["icon.file.markdown"] = "#4FE8FF",
            ["icon.file.project"] = "#82A2FF",
            ["icon.file.solution"] = "#C87CFF",
            ["icon.file.config"] = "#FF89D6"
        },
        Icons: DefaultIcons);

    public static ThemeDefinition Matrix { get; } = new(
        Id: MatrixId,
        Name: "Matrix",
        Base: "dark",
        Colors: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["background"] = "#050A06",
            ["foreground"] = "#C8F7C5",
            ["card"] = "#030704",
            ["cardForeground"] = "#C8F7C5",
            ["popover"] = "#030704",
            ["popoverForeground"] = "#C8F7C5",
            ["primary"] = "#00FF41",
            ["primaryForeground"] = "#030704",
            ["secondary"] = "#0E1F11",
            ["secondaryForeground"] = "#C8F7C5",
            ["muted"] = "#071109",
            ["mutedForeground"] = "#5EA864",
            ["accent"] = "#122B17",
            ["accentForeground"] = "#00FF41",
            ["destructive"] = "#FF4D4D",
            ["destructiveForeground"] = "#030704",
            ["border"] = "#14351A",
            ["input"] = "#0E1F11",
            ["ring"] = "#00FF41"
        },
        Editor: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["background"] = "#050A06",
            ["foreground"] = "#C8F7C5",
            ["lineHighlight"] = "#0B190D",
            ["selection"] = "#163B1C",
            ["gutterForeground"] = "#2E6F36",
            ["cursor"] = "#00FF41"
        },
        Tokens: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["syntax.keyword"] = "#00FF41",
            ["syntax.type"] = "#7DFF9B",
            ["syntax.method"] = "#00E676",
            ["syntax.string"] = "#A3F7B5",
            ["syntax.number"] = "#CCFF90",
            ["syntax.comment"] = "#3B7A43",
            ["syntax.tag"] = "#00FF41",
            ["syntax.attribute"] = "#69F0AE",
            ["syntax.property"] = "#80FF9E",
            ["syntax.operator"] = "#00C853",
            ["syntax.punctuation"] = "#5EA864",
            ["syntax.rainbow0"] = "#00FF41",
            ["syntax.rainbow1"] = "#39FF14",
            ["syntax.rainbow2"] = "#76FF03",
            ["syntax.rainbow3"] = "#00E676",
            ["syntax.rainbow4"] = "#69F0AE",
            ["syntax.rainbow5"] = "#1DE9B6",
            ["syntax.rainbow6"] = "#B9F6CA",
            ["diagnostic.error"] = "#FF4D4D",
            ["diagnostic.warning"] = "#EEFF41",
            ["diagnostic.info"] = "#1DE9B6",
            ["icon.folder"] = "#5EA864",
            ["icon.folderOpen"] = "#00FF41",
            ["icon.file"] = "#5EA864",
            ["icon.file.csharp"] = "#00FF41",
            ["icon.file.json"] = "#CCFF90",
            ["icon.file.markdown"] = "#69F0AE",
            ["icon.file.project"] = "#00E676",
            ["icon.file.solution"] = "#1DE9B6",
            ["icon.file.config"] = "#76FF03"
        },
        Icons: DefaultIcons);

    public static ThemeDefinition GetBase(string? baseName) =>
        string.Equals(baseName, "light", StringComparison.OrdinalIgnoreCase) ? Light : Dark;
}
