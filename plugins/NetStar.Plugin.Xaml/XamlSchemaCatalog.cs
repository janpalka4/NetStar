namespace NetStar.Plugin.Xaml;

public enum XamlDialectMask
{
    Both = Avalonia | Wpf,
    Avalonia = 1,
    Wpf = 2
}

public sealed record XamlPropertyInfo(
    string Name,
    string TypeName,
    string Description,
    XamlDialectMask Dialects = XamlDialectMask.Both,
    IReadOnlyList<string>? Values = null,
    bool IsAttached = false);

public sealed record XamlElementInfo(
    string Name,
    string Description,
    string? BaseType = null,
    XamlDialectMask Dialects = XamlDialectMask.Both,
    IReadOnlyList<XamlPropertyInfo>? Properties = null);

public sealed record XamlMarkupExtensionInfo(
    string Name,
    string Description,
    XamlDialectMask Dialects = XamlDialectMask.Both,
    IReadOnlyList<XamlPropertyInfo>? Parameters = null);

/// <summary>
/// Built-in schema catalog covering common, Avalonia AXAML, and WPF XAML elements,
/// inherited properties, attached properties, markup extensions, x: directives, and enum values.
/// </summary>
public static class XamlSchemaCatalog
{
    private static readonly string[] BoolValues = ["True", "False"];
    private static readonly string[] HAlignValues = ["Stretch", "Left", "Center", "Right"];
    private static readonly string[] VAlignValues = ["Stretch", "Top", "Center", "Bottom"];
    private static readonly string[] OrientationValues = ["Horizontal", "Vertical"];
    private static readonly string[] DockValues = ["Left", "Top", "Right", "Bottom"];
    private static readonly string[] VisibilityValues = ["Visible", "Hidden", "Collapsed"];
    private static readonly string[] TextAlignValues = ["Left", "Center", "Right", "Justify"];
    private static readonly string[] TextWrapValues = ["NoWrap", "Wrap", "WrapWithOverflow"];
    private static readonly string[] TextTrimValues = ["None", "CharacterEllipsis", "WordEllipsis"];
    private static readonly string[] FontWeightValues =
    [
        "Thin", "ExtraLight", "Light", "Normal", "Regular", "Medium",
        "SemiBold", "DemiBold", "Bold", "ExtraBold", "Black", "ExtraBlack"
    ];
    private static readonly string[] FontStyleValues = ["Normal", "Italic", "Oblique"];
    private static readonly string[] StretchValues = ["None", "Fill", "Uniform", "UniformToFill"];
    private static readonly string[] ScrollVisibilityValues = ["Disabled", "Auto", "Hidden", "Visible"];
    private static readonly string[] SelectionModeValues = ["Single", "Multiple", "Extended", "Toggle", "AlwaysSelected"];
    private static readonly string[] BindingModeValues = ["Default", "OneWay", "TwoWay", "OneTime", "OneWayToSource"];
    private static readonly string[] UpdateSourceTriggerValues = ["Default", "PropertyChanged", "LostFocus", "Explicit"];
    private static readonly string[] PlacementModeValues = ["Bottom", "Top", "Left", "Right", "Center", "Pointer", "Custom", "Mouse"];
    private static readonly string[] WindowStartupValues = ["Manual", "CenterScreen", "CenterOwner"];
    private static readonly string[] WindowStateValues = ["Normal", "Minimized", "Maximized", "FullScreen"];
    private static readonly string[] ResizeModeValues = ["NoResize", "CanMinimize", "CanResize", "CanResizeWithGrip"];
    private static readonly string[] SizeToContentValues = ["Manual", "Width", "Height", "WidthAndHeight"];
    private static readonly string[] ExtendClientAreaValues = ["Default", "NoChrome", "PreferSystemChrome", "OSXThickTitleBar"];
    private static readonly string[] ExpandDirectionValues = ["Down", "Up", "Left", "Right"];
    private static readonly string[] ClickModeValues = ["Release", "Press", "Hover"];
    private static readonly string[] FlowDirectionValues = ["LeftToRight", "RightToLeft"];
    private static readonly string[] CommonColors =
    [
        "Transparent", "White", "Black", "Gray", "DarkGray", "LightGray", "DimGray", "SlateGray",
        "Red", "DarkRed", "Crimson", "Orange", "DarkOrange", "Gold", "Yellow",
        "Green", "DarkGreen", "ForestGreen", "Lime", "Teal", "Cyan", "Aqua",
        "Blue", "DarkBlue", "Navy", "RoyalBlue", "SteelBlue", "SkyBlue", "CornflowerBlue", "DodgerBlue",
        "Purple", "Indigo", "Violet", "Magenta", "Pink"
    ];

    public static readonly IReadOnlyList<XamlPropertyInfo> XDirectives =
    [
        new("x:Class", "string", "Specifies the code-behind partial class name.", XamlDialectMask.Both),
        new("x:Name", "string", "Registers a name for the element in the XAML namescope.", XamlDialectMask.Both),
        new("x:Key", "object", "Unique key for an item inside a ResourceDictionary.", XamlDialectMask.Both),
        new("x:DataType", "Type", "Data type used for compiled bindings in Avalonia.", XamlDialectMask.Avalonia),
        new("x:CompileBindings", "bool", "Enables or disables compiled bindings for this subtree (Avalonia).", XamlDialectMask.Avalonia, BoolValues),
        new("x:Shared", "bool", "Determines whether a resource returns the same instance (WPF).", XamlDialectMask.Wpf, BoolValues),
        new("x:FieldModifier", "string", "Visibility modifier for generated field (private/public/internal/protected).", XamlDialectMask.Both, ["private", "public", "internal", "protected"]),
        new("x:TypeArguments", "string", "Generic type arguments for the element.", XamlDialectMask.Both),
        new("mc:Ignorable", "string", "Space-separated namespace prefixes ignored by the XAML processor.", XamlDialectMask.Both),
        new("d:DesignWidth", "double", "Design-time preview width.", XamlDialectMask.Both),
        new("d:DesignHeight", "double", "Design-time preview height.", XamlDialectMask.Both),
        new("d:DataContext", "object", "Design-time DataContext for previewers.", XamlDialectMask.Both),
        new("xmlns", "uri", "Default XML namespace declaration.", XamlDialectMask.Both),
        new("xmlns:x", "uri", "XAML language namespace declaration.", XamlDialectMask.Both, [XamlDialectDetector.Xaml2006Xmlns]),
        new("xmlns:d", "uri", "Design-time metadata namespace.", XamlDialectMask.Both, ["http://schemas.microsoft.com/expression/blend/2008"]),
        new("xmlns:mc", "uri", "Markup compatibility namespace.", XamlDialectMask.Both, ["http://schemas.openxmlformats.org/markup-compatibility/2006"])
    ];

    public static readonly IReadOnlyDictionary<string, IReadOnlyList<XamlPropertyInfo>> AttachedProperties =
        new Dictionary<string, IReadOnlyList<XamlPropertyInfo>>(StringComparer.Ordinal)
        {
            ["Grid"] =
            [
                new("Row", "int", "Zero-based row index inside a Grid.", XamlDialectMask.Both, IsAttached: true),
                new("Column", "int", "Zero-based column index inside a Grid.", XamlDialectMask.Both, IsAttached: true),
                new("RowSpan", "int", "Number of rows spanned by the element.", XamlDialectMask.Both, IsAttached: true),
                new("ColumnSpan", "int", "Number of columns spanned by the element.", XamlDialectMask.Both, IsAttached: true),
                new("IsSharedSizeScope", "bool", "Defines a shared-size scope for Grid columns/rows.", XamlDialectMask.Both, BoolValues, IsAttached: true)
            ],
            ["DockPanel"] =
            [
                new("Dock", "Dock", "Edge of the DockPanel to which the child is docked.", XamlDialectMask.Both, DockValues, IsAttached: true)
            ],
            ["Canvas"] =
            [
                new("Left", "double", "Distance from the left edge of the Canvas.", XamlDialectMask.Both, IsAttached: true),
                new("Top", "double", "Distance from the top edge of the Canvas.", XamlDialectMask.Both, IsAttached: true),
                new("Right", "double", "Distance from the right edge of the Canvas.", XamlDialectMask.Both, IsAttached: true),
                new("Bottom", "double", "Distance from the bottom edge of the Canvas.", XamlDialectMask.Both, IsAttached: true),
                new("ZIndex", "int", "Z-order of the element inside a Canvas.", XamlDialectMask.Both, IsAttached: true)
            ],
            ["Panel"] =
            [
                new("ZIndex", "int", "Z-order stacking index inside a Panel.", XamlDialectMask.Both, IsAttached: true)
            ],
            ["ScrollViewer"] =
            [
                new("HorizontalScrollBarVisibility", "ScrollBarVisibility", "Visibility of the horizontal scroll bar.", XamlDialectMask.Both, ScrollVisibilityValues, IsAttached: true),
                new("VerticalScrollBarVisibility", "ScrollBarVisibility", "Visibility of the vertical scroll bar.", XamlDialectMask.Both, ScrollVisibilityValues, IsAttached: true),
                new("CanContentScroll", "bool", "Enables logical scrolling in WPF.", XamlDialectMask.Wpf, BoolValues, IsAttached: true),
                new("IsScrollChainingEnabled", "bool", "Enables scroll chaining (Avalonia).", XamlDialectMask.Avalonia, BoolValues, IsAttached: true)
            ],
            ["ToolTip"] =
            [
                new("Tip", "object", "ToolTip content shown on hover (Avalonia).", XamlDialectMask.Avalonia, IsAttached: true),
                new("Placement", "PlacementMode", "Placement mode for the tooltip.", XamlDialectMask.Both, PlacementModeValues, IsAttached: true),
                new("ShowDelay", "int", "Delay before showing the tooltip (ms).", XamlDialectMask.Both, IsAttached: true),
                new("ServiceShowDuration", "int", "How long the tooltip stays visible (WPF).", XamlDialectMask.Wpf, IsAttached: true)
            ],
            ["AutomationProperties"] =
            [
                new("Name", "string", "Accessible name for screen readers.", XamlDialectMask.Both, IsAttached: true),
                new("HelpText", "string", "Accessible help text.", XamlDialectMask.Both, IsAttached: true),
                new("AutomationId", "string", "Automation identifier for UI tests.", XamlDialectMask.Both, IsAttached: true)
            ],
            ["TextElement"] =
            [
                new("FontFamily", "FontFamily", "Font family attached property.", XamlDialectMask.Both, IsAttached: true),
                new("FontSize", "double", "Font size attached property.", XamlDialectMask.Both, IsAttached: true),
                new("FontWeight", "FontWeight", "Font weight attached property.", XamlDialectMask.Both, FontWeightValues, IsAttached: true),
                new("Foreground", "Brush", "Foreground brush attached property.", XamlDialectMask.Both, CommonColors, IsAttached: true)
            ]
        };

    public static readonly IReadOnlyList<XamlMarkupExtensionInfo> MarkupExtensions =
    [
        new("Binding", "Creates a data binding to a property on the DataContext or another source.", XamlDialectMask.Both,
        [
            new("Path", "string", "Property path on the binding source."),
            new("Mode", "BindingMode", "Binding direction.", Values: BindingModeValues),
            new("ElementName", "string", "Name of another element to use as the binding source."),
            new("RelativeSource", "RelativeSource", "Relative source for the binding."),
            new("Source", "object", "Explicit source object for the binding."),
            new("Converter", "IValueConverter", "Value converter resource."),
            new("ConverterParameter", "object", "Parameter passed to the value converter."),
            new("StringFormat", "string", "Composite format string for the bound value."),
            new("FallbackValue", "object", "Value used when binding fails or is unresolved."),
            new("TargetNullValue", "object", "Value used when the source value is null."),
            new("UpdateSourceTrigger", "UpdateSourceTrigger", "When source updates occur.", Values: UpdateSourceTriggerValues),
            new("Delay", "int", "Delay in milliseconds before updating source.")
        ]),
        new("CompiledBinding", "Avalonia compiled binding verified at compile time.", XamlDialectMask.Avalonia,
        [
            new("Path", "string", "Compiled property path."),
            new("Mode", "BindingMode", "Binding direction.", Values: BindingModeValues),
            new("DataType", "Type", "Explicit source type for the compiled binding."),
            new("Converter", "IValueConverter", "Value converter resource."),
            new("StringFormat", "string", "Format string."),
            new("FallbackValue", "object", "Fallback value.")
        ]),
        new("ReflectionBinding", "Avalonia reflection-based binding (works even when compiled bindings are enabled).", XamlDialectMask.Avalonia,
        [
            new("Path", "string", "Property path."),
            new("Mode", "BindingMode", "Binding direction.", Values: BindingModeValues),
            new("ElementName", "string", "Source element name."),
            new("Converter", "IValueConverter", "Value converter resource."),
            new("StringFormat", "string", "Format string.")
        ]),
        new("StaticResource", "Looks up a resource once at XAML load time.", XamlDialectMask.Both, []),
        new("DynamicResource", "Looks up a resource dynamically and updates on theme/resource changes.", XamlDialectMask.Both, []),
        new("TemplateBinding", "Binds a property in a ControlTemplate to the templated parent.", XamlDialectMask.Both, []),
        new("RelativeSource", "Describes a binding source relative to the target element.", XamlDialectMask.Both,
        [
            new("Mode", "RelativeSourceMode", "Relative source mode.", Values: ["Self", "TemplatedParent", "FindAncestor", "PreviousData"]),
            new("AncestorType", "Type", "Type of ancestor to locate."),
            new("AncestorLevel", "int", "1-based level of ancestor to locate.")
        ]),
        new("x:Type", "Returns a System.Type reference.", XamlDialectMask.Both, []),
        new("x:Static", "References a static field, property, constant, or enum value.", XamlDialectMask.Both, []),
        new("x:Null", "Supplies a null value.", XamlDialectMask.Both, []),
        new("x:Reference", "References another named element in XAML.", XamlDialectMask.Both, []),
        new("OnPlatform", "Avalonia platform-conditional value.", XamlDialectMask.Avalonia,
        [
            new("Default", "object", "Default value."),
            new("Windows", "object", "Value on Windows."),
            new("macOS", "object", "Value on macOS."),
            new("Linux", "object", "Value on Linux.")
        ]),
        new("OnFormFactor", "Avalonia form-factor-conditional value.", XamlDialectMask.Avalonia,
        [
            new("Default", "object", "Default value."),
            new("Desktop", "object", "Value on desktop."),
            new("Mobile", "object", "Value on mobile.")
        ])
    ];

    public static readonly IReadOnlyDictionary<string, XamlElementInfo> Elements = BuildElements();

    private static Dictionary<string, XamlElementInfo> BuildElements()
    {
        var list = new List<XamlElementInfo>
        {
            // Base types (abstract/internal hierarchy for property inheritance)
            new("Object", "Base type of all XAML objects.", null, XamlDialectMask.Both, []),
            new("StyledElement", "Base element with Name, DataContext, Styles, and Resources.", "Object", XamlDialectMask.Both,
            [
                new("Name", "string", "Element identifier name."),
                new("DataContext", "object", "Data context for bindings."),
                new("Classes", "Classes", "Space-separated style classes (Avalonia).", XamlDialectMask.Avalonia),
                new("Tag", "object", "Arbitrary user data object."),
                new("Theme", "ControlTheme", "ControlTheme applied to the control (Avalonia).", XamlDialectMask.Avalonia)
            ]),
            new("Visual", "Base visual element.", "StyledElement", XamlDialectMask.Both,
            [
                new("IsVisible", "bool", "Controls whether the element is visible (Avalonia).", XamlDialectMask.Avalonia, BoolValues),
                new("Opacity", "double", "Opacity between 0.0 and 1.0."),
                new("ClipToBounds", "bool", "Clips child rendering to element bounds.", XamlDialectMask.Both, BoolValues),
                new("ZIndex", "int", "Rendering Z-order.", XamlDialectMask.Avalonia),
                new("RenderTransform", "Transform", "Transform applied when rendering."),
                new("RenderTransformOrigin", "RelativePoint", "Origin point for RenderTransform.")
            ]),
            new("Layoutable", "Base layout element with sizing and alignment properties.", "Visual", XamlDialectMask.Both,
            [
                new("Width", "double", "Explicit width of the element."),
                new("Height", "double", "Explicit height of the element."),
                new("MinWidth", "double", "Minimum width constraint."),
                new("MaxWidth", "double", "Maximum width constraint."),
                new("MinHeight", "double", "Minimum height constraint."),
                new("MaxHeight", "double", "Maximum height constraint."),
                new("Margin", "Thickness", "Outer spacing around the element."),
                new("HorizontalAlignment", "HorizontalAlignment", "Horizontal alignment in parent.", Values: HAlignValues),
                new("VerticalAlignment", "VerticalAlignment", "Vertical alignment in parent.", Values: VAlignValues),
                new("Visibility", "Visibility", "Element visibility (WPF). Use IsVisible in Avalonia.", XamlDialectMask.Wpf, VisibilityValues),
                new("FlowDirection", "FlowDirection", "Text and layout flow direction.", Values: FlowDirectionValues),
                new("UseLayoutRounding", "bool", "Rounds layout values to device pixels.", Values: BoolValues)
            ]),
            new("Control", "Base class for interactive UI controls.", "Layoutable", XamlDialectMask.Both,
            [
                new("IsEnabled", "bool", "Whether the control responds to user input.", Values: BoolValues),
                new("IsHitTestVisible", "bool", "Whether the control participates in hit testing.", Values: BoolValues),
                new("Focusable", "bool", "Whether the control can receive keyboard focus.", Values: BoolValues),
                new("IsTabStop", "bool", "Whether the control is included in tab navigation.", Values: BoolValues),
                new("TabIndex", "int", "Keyboard tab navigation order."),
                new("Cursor", "Cursor", "Mouse cursor shown over the control."),
                new("ToolTip", "object", "Tooltip content (WPF).", XamlDialectMask.Wpf),
                new("ContextMenu", "ContextMenu", "Context menu attached to the control."),
                new("Style", "Style", "Style applied to the control (WPF).", XamlDialectMask.Wpf),
                new("Template", "ControlTemplate", "ControlTemplate defining the visual tree."),
                new("Background", "Brush", "Background brush.", Values: CommonColors),
                new("Foreground", "Brush", "Foreground brush.", Values: CommonColors),
                new("BorderBrush", "Brush", "Border brush.", Values: CommonColors),
                new("BorderThickness", "Thickness", "Thickness of the border."),
                new("CornerRadius", "CornerRadius", "Corner radius of the border (Avalonia/TemplatedControl)."),
                new("Padding", "Thickness", "Inner spacing inside the control."),
                new("FontFamily", "FontFamily", "Font family name."),
                new("FontSize", "double", "Font size in device-independent pixels."),
                new("FontWeight", "FontWeight", "Font weight.", Values: FontWeightValues),
                new("FontStyle", "FontStyle", "Font style.", Values: FontStyleValues),
                new("HorizontalContentAlignment", "HorizontalAlignment", "Horizontal alignment of content.", Values: HAlignValues),
                new("VerticalContentAlignment", "VerticalAlignment", "Vertical alignment of content.", Values: VAlignValues)
            ]),
            new("ContentControl", "Control that displays a single piece of content.", "Control", XamlDialectMask.Both,
            [
                new("Content", "object", "Main content displayed inside the control."),
                new("ContentTemplate", "DataTemplate", "Template used to display Content."),
                new("ContentStringFormat", "string", "Format string for Content (WPF).", XamlDialectMask.Wpf)
            ]),
            new("HeaderedContentControl", "ContentControl with a Header.", "ContentControl", XamlDialectMask.Both,
            [
                new("Header", "object", "Header content."),
                new("HeaderTemplate", "DataTemplate", "Template used to display Header.")
            ]),
            new("ItemsControl", "Control that presents a collection of items.", "Control", XamlDialectMask.Both,
            [
                new("ItemsSource", "IEnumerable", "Collection source for items."),
                new("ItemTemplate", "DataTemplate", "DataTemplate used for each item."),
                new("ItemsPanel", "ItemsPanelTemplate", "Panel template used to arrange items."),
                new("DisplayMemberPath", "string", "Path to display property on items (WPF).", XamlDialectMask.Wpf)
            ]),
            new("SelectingItemsControl", "ItemsControl supporting selection.", "ItemsControl", XamlDialectMask.Both,
            [
                new("SelectedItem", "object", "Currently selected item."),
                new("SelectedIndex", "int", "Zero-based index of the selected item."),
                new("SelectedValue", "object", "Selected value."),
                new("SelectedValueBinding", "Binding", "Binding for selected value (Avalonia).", XamlDialectMask.Avalonia),
                new("SelectedValuePath", "string", "Property path for selected value (WPF).", XamlDialectMask.Wpf)
            ]),
            new("Panel", "Base class for layout panels holding multiple children.", "Layoutable", XamlDialectMask.Both,
            [
                new("Background", "Brush", "Background brush of the panel.", Values: CommonColors)
            ]),
            new("Shape", "Base class for 2D vector shapes.", "Layoutable", XamlDialectMask.Both,
            [
                new("Fill", "Brush", "Brush filling the interior.", Values: CommonColors),
                new("Stroke", "Brush", "Brush outlining the shape.", Values: CommonColors),
                new("StrokeThickness", "double", "Width of the outline stroke."),
                new("Stretch", "Stretch", "How the shape stretches to fill space.", Values: StretchValues)
            ]),

            // Top-level / root elements
            new("Application", "Root application definition.", "Object", XamlDialectMask.Both,
            [
                new("RequestedThemeVariant", "ThemeVariant", "Requested theme variant (Avalonia).", XamlDialectMask.Avalonia, ["Default", "Light", "Dark"]),
                new("StartupUri", "Uri", "Initial window URI (WPF).", XamlDialectMask.Wpf),
                new("ShutdownMode", "ShutdownMode", "When the application shuts down (WPF).", XamlDialectMask.Wpf, ["OnLastWindowClose", "OnMainWindowClose", "OnExplicitShutdown"])
            ]),
            new("Window", "Top-level desktop window.", "ContentControl", XamlDialectMask.Both,
            [
                new("Title", "string", "Window title displayed in the title bar."),
                new("Icon", "WindowIcon", "Window icon."),
                new("WindowStartupLocation", "WindowStartupLocation", "Initial screen position.", Values: WindowStartupValues),
                new("WindowState", "WindowState", "Current window state.", Values: WindowStateValues),
                new("SizeToContent", "SizeToContent", "Automatically sizes window to its content.", Values: SizeToContentValues),
                new("CanResize", "bool", "Whether the window can be resized (Avalonia).", XamlDialectMask.Avalonia, BoolValues),
                new("ResizeMode", "ResizeMode", "Window resize mode (WPF).", XamlDialectMask.Wpf, ResizeModeValues),
                new("Topmost", "bool", "Keeps window above other windows.", Values: BoolValues),
                new("ShowInTaskbar", "bool", "Displays window button in the OS taskbar.", Values: BoolValues),
                new("SystemDecorations", "SystemDecorations", "Window chrome decorations (Avalonia).", XamlDialectMask.Avalonia, ["None", "BorderOnly", "Full"]),
                new("ExtendClientAreaToDecorationsHint", "bool", "Extends client area into title bar (Avalonia).", XamlDialectMask.Avalonia, BoolValues),
                new("ExtendClientAreaChromeHints", "ExtendClientAreaChromeHints", "Chrome hints for extended client area (Avalonia).", XamlDialectMask.Avalonia, ExtendClientAreaValues),
                new("TransparencyLevelHint", "WindowTransparencyLevel", "Window transparency hint (Avalonia).", XamlDialectMask.Avalonia, ["None", "Transparent", "Blur", "AcrylicBlur", "Mica"]),
                new("AllowsTransparency", "bool", "Enables window transparency (WPF).", XamlDialectMask.Wpf, BoolValues),
                new("WindowStyle", "WindowStyle", "Window border style (WPF).", XamlDialectMask.Wpf, ["SingleBorderWindow", "None", "ThreeDBorderWindow", "ToolWindow"])
            ]),
            new("UserControl", "Reusable composite UI control.", "ContentControl", XamlDialectMask.Both, []),
            new("Page", "Navigable page hosted in a Frame or NavigationWindow (WPF).", "ContentControl", XamlDialectMask.Wpf,
            [
                new("Title", "string", "Page title.")
            ]),
            new("Frame", "Content control supporting page navigation (WPF).", "ContentControl", XamlDialectMask.Wpf,
            [
                new("Source", "Uri", "URI of the page to navigate to."),
                new("NavigationUIVisibility", "NavigationUIVisibility", "Visibility of built-in navigation chrome.", Values: ["Automatic", "Visible", "Hidden"])
            ]),
            new("ResourceDictionary", "Dictionary holding reusable XAML resources.", "Object", XamlDialectMask.Both,
            [
                new("Source", "Uri", "URI of an external ResourceDictionary to merge.")
            ]),

            // Layout Panels
            new("Grid", "Arranges children in flexible rows and columns.", "Panel", XamlDialectMask.Both,
            [
                new("RowDefinitions", "RowDefinitions", "Shorthand row definitions (e.g. 'Auto,*,100').", XamlDialectMask.Avalonia),
                new("ColumnDefinitions", "ColumnDefinitions", "Shorthand column definitions (e.g. 'Auto,*,100').", XamlDialectMask.Avalonia),
                new("RowSpacing", "double", "Vertical spacing between rows (Avalonia).", XamlDialectMask.Avalonia),
                new("ColumnSpacing", "double", "Horizontal spacing between columns (Avalonia).", XamlDialectMask.Avalonia),
                new("ShowGridLines", "bool", "Displays diagnostic grid lines.", Values: BoolValues)
            ]),
            new("RowDefinition", "Defines a row inside a Grid.", "Object", XamlDialectMask.Both,
            [
                new("Height", "GridLength", "Row height (e.g. 'Auto', '*', '2*', '40')."),
                new("MinHeight", "double", "Minimum row height."),
                new("MaxHeight", "double", "Maximum row height."),
                new("SharedSizeGroup", "string", "Shared size group name.")
            ]),
            new("ColumnDefinition", "Defines a column inside a Grid.", "Object", XamlDialectMask.Both,
            [
                new("Width", "GridLength", "Column width (e.g. 'Auto', '*', '2*', '120')."),
                new("MinWidth", "double", "Minimum column width."),
                new("MaxWidth", "double", "Maximum column width."),
                new("SharedSizeGroup", "string", "Shared size group name.")
            ]),
            new("StackPanel", "Stacks child elements vertically or horizontally.", "Panel", XamlDialectMask.Both,
            [
                new("Orientation", "Orientation", "Stacking direction.", Values: OrientationValues),
                new("Spacing", "double", "Spacing between child elements (Avalonia).", XamlDialectMask.Avalonia)
            ]),
            new("DockPanel", "Docks children along its edges.", "Panel", XamlDialectMask.Both,
            [
                new("LastChildFill", "bool", "Whether the last child fills remaining space.", Values: BoolValues)
            ]),
            new("WrapPanel", "Positions children sequentially and wraps to the next line.", "Panel", XamlDialectMask.Both,
            [
                new("Orientation", "Orientation", "Wrapping direction.", Values: OrientationValues),
                new("ItemWidth", "double", "Fixed width for each item."),
                new("ItemHeight", "double", "Fixed height for each item.")
            ]),
            new("Canvas", "Positions children using explicit Left/Top/Right/Bottom coordinates.", "Panel", XamlDialectMask.Both, []),
            new("UniformGrid", "Arranges children in equal-sized grid cells.", "Panel", XamlDialectMask.Both,
            [
                new("Rows", "int", "Number of rows."),
                new("Columns", "int", "Number of columns."),
                new("FirstColumn", "int", "Starting column index in the first row.")
            ]),
            new("Border", "Draws a border and background around a single child.", "Layoutable", XamlDialectMask.Both,
            [
                new("Background", "Brush", "Background brush.", Values: CommonColors),
                new("BorderBrush", "Brush", "Border brush.", Values: CommonColors),
                new("BorderThickness", "Thickness", "Border thickness."),
                new("CornerRadius", "CornerRadius", "Corner radius."),
                new("Padding", "Thickness", "Inner padding."),
                new("BoxShadow", "BoxShadows", "CSS-like box shadow (Avalonia).", XamlDialectMask.Avalonia)
            ]),
            new("ScrollViewer", "Provides a scrollable area for content.", "ContentControl", XamlDialectMask.Both,
            [
                new("HorizontalScrollBarVisibility", "ScrollBarVisibility", "Horizontal scrollbar mode.", Values: ScrollVisibilityValues),
                new("VerticalScrollBarVisibility", "ScrollBarVisibility", "Vertical scrollbar mode.", Values: ScrollVisibilityValues),
                new("AllowAutoHide", "bool", "Automatically hides scrollbars when idle (Avalonia).", XamlDialectMask.Avalonia, BoolValues)
            ]),
            new("SplitView", "Two-pane layout with a collapsible side pane (Avalonia).", "ContentControl", XamlDialectMask.Avalonia,
            [
                new("IsPaneOpen", "bool", "Whether the pane is expanded.", Values: BoolValues),
                new("Pane", "object", "Content of the side pane."),
                new("DisplayMode", "SplitViewDisplayMode", "How the pane interacts with content.", Values: ["Inline", "CompactInline", "Overlay", "CompactOverlay"]),
                new("OpenPaneLength", "double", "Width of the expanded pane."),
                new("CompactPaneLength", "double", "Width of the compact pane."),
                new("PanePlacement", "SplitViewPanePlacement", "Side of the pane.", Values: ["Left", "Right"])
            ]),
            new("Viewbox", "Scales a single child element to fit available space.", "Layoutable", XamlDialectMask.Both,
            [
                new("Stretch", "Stretch", "Stretch mode.", Values: StretchValues),
                new("StretchDirection", "StretchDirection", "Allowed scaling direction.", Values: ["Both", "UpOnly", "DownOnly"])
            ]),

            // Text & Input controls
            new("TextBlock", "Displays lightweight formatted text.", "Layoutable", XamlDialectMask.Both,
            [
                new("Text", "string", "Text content to display."),
                new("TextAlignment", "TextAlignment", "Horizontal text alignment.", Values: TextAlignValues),
                new("TextWrapping", "TextWrapping", "Line wrapping behavior.", Values: TextWrapValues),
                new("TextTrimming", "TextTrimming", "Overflow trimming behavior.", Values: TextTrimValues),
                new("TextDecorations", "TextDecorations", "Underline/strikethrough decorations."),
                new("LineHeight", "double", "Height of each line."),
                new("Foreground", "Brush", "Text brush.", Values: CommonColors),
                new("Background", "Brush", "Background brush.", Values: CommonColors),
                new("Padding", "Thickness", "Inner padding."),
                new("FontFamily", "FontFamily", "Font family name."),
                new("FontSize", "double", "Font size."),
                new("FontWeight", "FontWeight", "Font weight.", Values: FontWeightValues),
                new("FontStyle", "FontStyle", "Font style.", Values: FontStyleValues),
                new("MaxLines", "int", "Maximum visible lines (Avalonia).", XamlDialectMask.Avalonia)
            ]),
            new("TextBox", "Editable single-line or multi-line text input.", "Control", XamlDialectMask.Both,
            [
                new("Text", "string", "Current text value."),
                new("Watermark", "string", "Placeholder text when empty (Avalonia).", XamlDialectMask.Avalonia),
                new("PlaceholderText", "string", "Placeholder text.", XamlDialectMask.Both),
                new("AcceptsReturn", "bool", "Allows Enter to insert newlines.", Values: BoolValues),
                new("AcceptsTab", "bool", "Allows Tab to insert tab characters.", Values: BoolValues),
                new("IsReadOnly", "bool", "Prevents editing while keeping text selectable.", Values: BoolValues),
                new("MaxLength", "int", "Maximum character count."),
                new("PasswordChar", "char", "Mask character for password input (Avalonia).", XamlDialectMask.Avalonia),
                new("TextAlignment", "TextAlignment", "Horizontal text alignment.", Values: TextAlignValues),
                new("TextWrapping", "TextWrapping", "Line wrapping behavior.", Values: TextWrapValues),
                new("CaretBrush", "Brush", "Brush for the text caret.", Values: CommonColors)
            ]),
            new("PasswordBox", "Control designed for entering masked passwords (WPF).", "Control", XamlDialectMask.Wpf,
            [
                new("Password", "string", "Password value."),
                new("PasswordChar", "char", "Mask character."),
                new("MaxLength", "int", "Maximum password length.")
            ]),
            new("NumericUpDown", "Numeric input with increment/decrement spinners (Avalonia).", "Control", XamlDialectMask.Avalonia,
            [
                new("Value", "decimal?", "Current numeric value."),
                new("Minimum", "decimal", "Minimum allowed value."),
                new("Maximum", "decimal", "Maximum allowed value."),
                new("Increment", "decimal", "Step size for spinner buttons."),
                new("FormatString", "string", "Numeric format string."),
                new("ShowButtonSpinner", "bool", "Shows or hides up/down buttons.", Values: BoolValues)
            ]),
            new("AutoCompleteBox", "Text box with dropdown suggestions (Avalonia).", "Control", XamlDialectMask.Avalonia,
            [
                new("Text", "string", "Current text."),
                new("ItemsSource", "IEnumerable", "Suggestion items."),
                new("SelectedItem", "object", "Selected suggestion item."),
                new("Watermark", "string", "Placeholder text."),
                new("FilterMode", "AutoCompleteFilterMode", "How suggestions are filtered.", Values: ["None", "StartsWith", "StartsWithOrdinal", "Contains", "ContainsOrdinal", "Equals"])
            ]),

            // Buttons & Selection
            new("Button", "Clickable button triggering a Command or Click event.", "ContentControl", XamlDialectMask.Both,
            [
                new("Command", "ICommand", "Command executed when clicked."),
                new("CommandParameter", "object", "Parameter passed to Command."),
                new("ClickMode", "ClickMode", "When Click fires.", Values: ClickModeValues),
                new("IsDefault", "bool", "Activated by pressing Enter.", Values: BoolValues),
                new("IsCancel", "bool", "Activated by pressing Escape.", Values: BoolValues),
                new("HotKey", "KeyGesture", "Keyboard shortcut activating the button (Avalonia).", XamlDialectMask.Avalonia)
            ]),
            new("ToggleButton", "Button that toggles between checked and unchecked states.", "ContentControl", XamlDialectMask.Both,
            [
                new("IsChecked", "bool?", "Current checked state.", Values: BoolValues),
                new("IsThreeState", "bool", "Supports indeterminate state.", Values: BoolValues),
                new("Command", "ICommand", "Command executed when toggled."),
                new("CommandParameter", "object", "Parameter passed to Command.")
            ]),
            new("CheckBox", "Checkable box control.", "ContentControl", XamlDialectMask.Both,
            [
                new("IsChecked", "bool?", "Current checked state.", Values: BoolValues),
                new("IsThreeState", "bool", "Supports indeterminate state.", Values: BoolValues),
                new("Command", "ICommand", "Command executed when toggled.")
            ]),
            new("RadioButton", "Mutually exclusive option button.", "ContentControl", XamlDialectMask.Both,
            [
                new("IsChecked", "bool?", "Current checked state.", Values: BoolValues),
                new("GroupName", "string", "Name grouping mutually exclusive radio buttons."),
                new("Command", "ICommand", "Command executed when selected.")
            ]),
            new("ComboBox", "Dropdown selection control.", "SelectingItemsControl", XamlDialectMask.Both,
            [
                new("PlaceholderText", "string", "Hint text when nothing is selected (Avalonia).", XamlDialectMask.Avalonia),
                new("IsDropDownOpen", "bool", "Whether the dropdown is open.", Values: BoolValues),
                new("IsEditable", "bool", "Allows typing custom text (WPF).", XamlDialectMask.Wpf, BoolValues),
                new("MaxDropDownHeight", "double", "Maximum height of the dropdown list.")
            ]),
            new("ListBox", "Scrollable list of selectable items.", "SelectingItemsControl", XamlDialectMask.Both,
            [
                new("SelectionMode", "SelectionMode", "Single or multiple selection mode.", Values: SelectionModeValues),
                new("SelectedItems", "IList", "Collection of selected items.")
            ]),
            new("ListView", "List control supporting GridView columns (WPF).", "SelectingItemsControl", XamlDialectMask.Wpf,
            [
                new("SelectionMode", "SelectionMode", "Selection mode.", Values: SelectionModeValues),
                new("View", "ViewBase", "View layout (e.g. GridView).")
            ]),
            new("DataGrid", "Tabular data control with sortable/editable columns.", "SelectingItemsControl", XamlDialectMask.Both,
            [
                new("AutoGenerateColumns", "bool", "Automatically generate columns from item properties.", Values: BoolValues),
                new("IsReadOnly", "bool", "Disables cell editing.", Values: BoolValues),
                new("CanUserReorderColumns", "bool", "Allows column reordering.", Values: BoolValues),
                new("CanUserResizeColumns", "bool", "Allows column resizing.", Values: BoolValues),
                new("CanUserSortColumns", "bool", "Allows column sorting.", Values: BoolValues),
                new("GridLinesVisibility", "DataGridGridLinesVisibility", "Which grid lines are shown.", Values: ["None", "Horizontal", "Vertical", "All"])
            ]),
            new("TreeView", "Hierarchical tree of expandable items.", "SelectingItemsControl", XamlDialectMask.Both, []),
            new("TabControl", "Container presenting content organized into tabs.", "SelectingItemsControl", XamlDialectMask.Both,
            [
                new("TabStripPlacement", "Dock", "Edge where tab headers are placed.", Values: DockValues)
            ]),
            new("TabItem", "Individual tab inside a TabControl.", "HeaderedContentControl", XamlDialectMask.Both,
            [
                new("IsSelected", "bool", "Whether this tab is active.", Values: BoolValues)
            ]),
            new("Expander", "Header with collapsible content area.", "HeaderedContentControl", XamlDialectMask.Both,
            [
                new("IsExpanded", "bool", "Whether content is expanded.", Values: BoolValues),
                new("ExpandDirection", "ExpandDirection", "Expansion direction.", Values: ExpandDirectionValues)
            ]),
            new("GroupBox", "Bordered container with a header label (WPF).", "HeaderedContentControl", XamlDialectMask.Wpf, []),
            new("Menu", "Top-level horizontal menu bar.", "ItemsControl", XamlDialectMask.Both, []),
            new("MenuItem", "Item inside a Menu or ContextMenu.", "HeaderedContentControl", XamlDialectMask.Both,
            [
                new("Command", "ICommand", "Command executed when clicked."),
                new("CommandParameter", "object", "Command parameter."),
                new("InputGesture", "KeyGesture", "Shortcut hint text (Avalonia).", XamlDialectMask.Avalonia),
                new("InputGestureText", "string", "Shortcut hint text (WPF).", XamlDialectMask.Wpf),
                new("IsChecked", "bool", "Checkmark state.", Values: BoolValues),
                new("StaysOpenOnClick", "bool", "Keeps menu open after click.", Values: BoolValues)
            ]),
            new("ContextMenu", "Popup menu attached to a control.", "ItemsControl", XamlDialectMask.Both,
            [
                new("Placement", "PlacementMode", "Placement mode (Avalonia).", XamlDialectMask.Avalonia, PlacementModeValues)
            ]),
            new("Separator", "Visual divider between items.", "Control", XamlDialectMask.Both, []),
            new("Slider", "Range slider control.", "Control", XamlDialectMask.Both,
            [
                new("Value", "double", "Current slider value."),
                new("Minimum", "double", "Minimum value."),
                new("Maximum", "double", "Maximum value."),
                new("SmallChange", "double", "Small step increment."),
                new("LargeChange", "double", "Large step increment."),
                new("Orientation", "Orientation", "Slider orientation.", Values: OrientationValues),
                new("IsSnapToTickEnabled", "bool", "Snaps thumb to ticks.", Values: BoolValues),
                new("TickFrequency", "double", "Interval between tick marks.")
            ]),
            new("ProgressBar", "Displays task completion progress.", "Control", XamlDialectMask.Both,
            [
                new("Value", "double", "Current progress value."),
                new("Minimum", "double", "Minimum value."),
                new("Maximum", "double", "Maximum value."),
                new("IsIndeterminate", "bool", "Displays continuous animation.", Values: BoolValues),
                new("ShowProgressText", "bool", "Shows percentage label (Avalonia).", XamlDialectMask.Avalonia, BoolValues),
                new("Orientation", "Orientation", "Progress bar orientation.", Values: OrientationValues)
            ]),
            new("Image", "Displays a raster or vector image.", "Layoutable", XamlDialectMask.Both,
            [
                new("Source", "IImage", "Image source URI or resource."),
                new("Stretch", "Stretch", "How the image fits its bounds.", Values: StretchValues),
                new("StretchDirection", "StretchDirection", "Allowed scaling direction.", Values: ["Both", "UpOnly", "DownOnly"])
            ]),
            new("Path", "Renders arbitrary geometry.", "Shape", XamlDialectMask.Both,
            [
                new("Data", "Geometry", "Geometry path markup data (e.g. 'M 0,0 L 10,10').")
            ]),
            new("Rectangle", "Rectangular vector shape.", "Shape", XamlDialectMask.Both,
            [
                new("RadiusX", "double", "Horizontal corner radius."),
                new("RadiusY", "double", "Vertical corner radius.")
            ]),
            new("Ellipse", "Circular or elliptical vector shape.", "Shape", XamlDialectMask.Both, []),
            new("Line", "Straight line vector shape.", "Shape", XamlDialectMask.Both,
            [
                new("X1", "double", "Start X coordinate."),
                new("Y1", "double", "Start Y coordinate."),
                new("X2", "double", "End X coordinate."),
                new("Y2", "double", "End Y coordinate.")
            ]),
            new("GridSplitter", "Draggable divider for resizing Grid rows or columns.", "Control", XamlDialectMask.Both,
            [
                new("ResizeDirection", "GridResizeDirection", "Rows or Columns.", Values: ["Auto", "Columns", "Rows"]),
                new("ShowsPreview", "bool", "Shows preview bar while dragging.", Values: BoolValues)
            ]),
            new("DatePicker", "Date selection control.", "Control", XamlDialectMask.Both,
            [
                new("SelectedDate", "DateTime?", "Selected date.")
            ]),
            new("TimePicker", "Time selection control (Avalonia).", "Control", XamlDialectMask.Avalonia,
            [
                new("SelectedTime", "TimeSpan?", "Selected time.")
            ]),
            new("Calendar", "Month calendar control.", "Control", XamlDialectMask.Both,
            [
                new("SelectedDate", "DateTime?", "Selected date."),
                new("DisplayDate", "DateTime", "Displayed month date.")
            ]),
            new("ContentPresenter", "Placeholder that displays Content inside a template.", "Layoutable", XamlDialectMask.Both,
            [
                new("Content", "object", "Content to display."),
                new("ContentTemplate", "DataTemplate", "Template for Content.")
            ]),

            // Styling & Templates
            new("Styles", "Collection of Avalonia Style elements.", "Object", XamlDialectMask.Avalonia, []),
            new("Style", "Defines property setters for matching controls.", "Object", XamlDialectMask.Both,
            [
                new("Selector", "Selector", "CSS-like selector targeting controls (Avalonia).", XamlDialectMask.Avalonia),
                new("TargetType", "Type", "Target control type (WPF).", XamlDialectMask.Wpf),
                new("BasedOn", "Style", "Base style to inherit setters from (WPF).", XamlDialectMask.Wpf)
            ]),
            new("ControlTheme", "Avalonia reusable control theme defining Template and Setters.", "Object", XamlDialectMask.Avalonia,
            [
                new("TargetType", "Type", "Target control type."),
                new("BasedOn", "ControlTheme", "Base ControlTheme to inherit from.")
            ]),
            new("StyleInclude", "Includes styles from an external AXAML file (Avalonia).", "Object", XamlDialectMask.Avalonia,
            [
                new("Source", "Uri", "URI of the style file (e.g. 'avares://MyApp/Styles.axaml').")
            ]),
            new("ResourceInclude", "Includes resources from an external AXAML file (Avalonia).", "Object", XamlDialectMask.Avalonia,
            [
                new("Source", "Uri", "URI of the resource file.")
            ]),
            new("Setter", "Sets a property value within a Style or ControlTheme.", "Object", XamlDialectMask.Both,
            [
                new("Property", "string", "Property name to set."),
                new("Value", "object", "Value to assign to the property.")
            ]),
            new("DataTemplate", "Defines the visual representation of a data object.", "Object", XamlDialectMask.Both,
            [
                new("DataType", "Type", "Data type this template applies to.")
            ]),
            new("ControlTemplate", "Defines the visual tree of a templated control.", "Object", XamlDialectMask.Both,
            [
                new("TargetType", "Type", "Target control type.")
            ]),
            new("ItemsPanelTemplate", "Defines the panel used by an ItemsControl.", "Object", XamlDialectMask.Both, []),
            new("Trigger", "WPF property trigger inside a Style or ControlTemplate.", "Object", XamlDialectMask.Wpf,
            [
                new("Property", "string", "Property to watch."),
                new("Value", "object", "Value that activates the trigger.")
            ]),
            new("DataTrigger", "WPF data-bound trigger.", "Object", XamlDialectMask.Wpf,
            [
                new("Binding", "Binding", "Binding expression to watch."),
                new("Value", "object", "Value that activates the trigger.")
            ]),
            new("SolidColorBrush", "Paints an area with a solid color.", "Object", XamlDialectMask.Both,
            [
                new("Color", "Color", "Solid color value.", Values: CommonColors),
                new("Opacity", "double", "Opacity between 0.0 and 1.0.")
            ]),
            new("LinearGradientBrush", "Paints an area with a linear color gradient.", "Object", XamlDialectMask.Both,
            [
                new("StartPoint", "Point", "Start point of gradient."),
                new("EndPoint", "Point", "End point of gradient.")
            ]),
            new("GradientStop", "Color stop in a gradient brush.", "Object", XamlDialectMask.Both,
            [
                new("Color", "Color", "Stop color.", Values: CommonColors),
                new("Offset", "double", "Position between 0.0 and 1.0.")
            ])
        };

        return list.ToDictionary(e => e.Name, StringComparer.Ordinal);
    }

    public static bool MatchesDialect(XamlDialectMask mask, XamlDialect dialect) => dialect switch
    {
        XamlDialect.Avalonia => (mask & XamlDialectMask.Avalonia) != 0,
        XamlDialect.Wpf => (mask & XamlDialectMask.Wpf) != 0,
        _ => true
    };

    public static IEnumerable<XamlElementInfo> GetElementsForDialect(XamlDialect dialect) =>
        Elements.Values.Where(e =>
            MatchesDialect(e.Dialects, dialect) &&
            e.Name is not ("Object" or "StyledElement" or "Visual" or "Layoutable" or "SelectingItemsControl"));

    public static IReadOnlyList<XamlPropertyInfo> GetPropertiesForElement(string elementName, XamlDialect dialect)
    {
        // Strip namespace prefix if any (e.g. local:MyControl)
        var colon = elementName.IndexOf(':');
        var shortName = colon >= 0 ? elementName[(colon + 1)..] : elementName;

        var result = new List<XamlPropertyInfo>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        if (Elements.TryGetValue(shortName, out var info))
        {
            var current = info;
            while (current is not null)
            {
                if (current.Properties is not null)
                {
                    foreach (var prop in current.Properties)
                    {
                        if (MatchesDialect(prop.Dialects, dialect) && seen.Add(prop.Name))
                        {
                            result.Add(prop);
                        }
                    }
                }

                current = current.BaseType is not null && Elements.TryGetValue(current.BaseType, out var parent)
                    ? parent
                    : null;
            }
        }
        else if (Elements.TryGetValue("Control", out var fallbackControl))
        {
            // Unknown custom control — offer common Control properties
            var current = fallbackControl;
            while (current is not null)
            {
                if (current.Properties is not null)
                {
                    foreach (var prop in current.Properties)
                    {
                        if (MatchesDialect(prop.Dialects, dialect) && seen.Add(prop.Name))
                        {
                            result.Add(prop);
                        }
                    }
                }

                current = current.BaseType is not null && Elements.TryGetValue(current.BaseType, out var parent)
                    ? parent
                    : null;
            }
        }

        return result;
    }

    public static XamlPropertyInfo? FindProperty(string elementName, string propertyName, XamlDialect dialect)
    {
        var dot = propertyName.IndexOf('.');
        if (dot > 0)
        {
            var owner = propertyName[..dot];
            var propName = propertyName[(dot + 1)..];
            if (AttachedProperties.TryGetValue(owner, out var attached))
            {
                return attached.FirstOrDefault(p =>
                    p.Name.Equals(propName, StringComparison.Ordinal) &&
                    MatchesDialect(p.Dialects, dialect));
            }

            return null;
        }

        if (propertyName.Contains(':'))
        {
            return XDirectives.FirstOrDefault(d =>
                d.Name.Equals(propertyName, StringComparison.Ordinal) &&
                MatchesDialect(d.Dialects, dialect));
        }

        return GetPropertiesForElement(elementName, dialect)
            .FirstOrDefault(p => p.Name.Equals(propertyName, StringComparison.Ordinal));
    }

    public static XamlMarkupExtensionInfo? FindMarkupExtension(string name, XamlDialect dialect) =>
        MarkupExtensions.FirstOrDefault(m =>
            MatchesDialect(m.Dialects, dialect) &&
            (m.Name.Equals(name, StringComparison.Ordinal) ||
             (m.Name + "Extension").Equals(name, StringComparison.Ordinal)));

    public static IReadOnlyList<string> GetCommonColors() => CommonColors;
}
