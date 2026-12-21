# WPF XAML and Avalonia AXAML Support

`NetStar.Plugin.Xaml` adds IDE language support for both **WPF XAML** (`.xaml`) and **Avalonia AXAML** (`.axaml`) files. It layers on top of `NetStar.Plugin.Xml` (`BaseLanguageId = "xml"`, `Priority = 10`), reusing base XML syntax highlighting while adding XAML-specific features.

## Dialect Detection

`XamlDialectDetector` automatically detects whether a file targets **Avalonia** or **WPF**:

- **Namespaces**: `https://github.com/avaloniaui` (Avalonia) vs. `http://schemas.microsoft.com/winfx/2006/xaml/presentation` (WPF).
- **Dialect markers**: `x:CompileBindings`, `x:DataType`, `avares://` (Avalonia) vs. `pack://application:` (WPF).
- **File extension fallback**: `.axaml` → Avalonia, `.xaml` → WPF.

The detector also extracts document-local metadata: declared `xmlns` prefixes, `x:Name` / `Name` identifiers, `x:Key` resource keys, `x:Class`, and `x:DataType` / `d:DataContext`.

## Features

### Autocompletion (`XamlCompletionProvider`)
- **Elements / controls**: dialect-filtered suggestions (e.g., `NumericUpDown`, `SplitView`, `Styles`, `ControlTheme` for Avalonia; `PasswordBox`, `GroupBox`, `Frame`, `ListView` for WPF).
- **Property elements & closing tags**: `<Grid.RowDefinitions>`, `<Window.Resources>`, `<Window.Styles>` (Avalonia), and automatic closing tag suggestions after `</`.
- **Attributes & inheritance**: element properties inherited from base classes (`Control`, `ContentControl`, `ItemsControl`, `Layoutable`, `Visual`, `StyledElement`, `Panel`, `Shape`), excluding attributes already present on the element.
- **Attached properties**: `Grid.*`, `DockPanel.*`, `Canvas.*`, `Panel.*`, `ScrollViewer.*`, `ToolTip.*`, `AutomationProperties.*`, `TextElement.*`.
- **Directives**: `x:Class`, `x:Name`, `x:Key`, `x:DataType`, `x:CompileBindings`, `x:Shared`, `xmlns:*`, `d:*`, `mc:Ignorable`.
- **Attribute values**: enum values (`HorizontalAlignment`, `VerticalAlignment`, `Orientation`, `Dock`, `Visibility`, `FontWeight`, `Stretch`, etc.), common color names, and `avares://` / `pack://application:,,,/` URI hints.
- **Markup extensions**: `{Binding ...}`, `{CompiledBinding ...}`, `{ReflectionBinding ...}`, `{StaticResource ...}`, `{DynamicResource ...}`, `{TemplateBinding ...}`, `{RelativeSource ...}`, `{x:Type ...}`, `{x:Static ...}`, `{x:Null}`, `{x:Reference ...}`, `{OnPlatform ...}`, `{OnFormFactor ...}`.
  - Suggests extension parameters (`Path=`, `Mode=`, `ElementName=`, `Converter=`, etc.) and enum values.
  - Suggests document `x:Key` values inside `{StaticResource ...}` / `{DynamicResource ...}`.
  - Suggests document `x:Name` values for `ElementName=` and `{x:Reference ...}`.
- **ViewModel Binding paths**: when `x:DataType` or `d:DataContext` references a local C# type, `XamlProjectSymbolScanner` opportunistically scans nearby `.cs` files to suggest public properties, `ICommand` properties, and `CommunityToolkit.Mvvm` `[ObservableProperty]` / `[RelayCommand]` members.

### Layered Syntax Highlighting (`XamlSyntaxHighlighter`)
Runs on top of `XmlSyntaxHighlighter` to highlight:
- Markup extension braces, extension names (`Type`), and named parameters (`Property`).
- `x:` and `xmlns` directives (`Keyword`).
- Attached property owner/member segments and property-element dots.

### Diagnostics (`XamlDiagnosticProvider`)
Real-time checks:
- `XAML001`–`XAML009`: unterminated comments/CDATA/strings, duplicate attributes, unbalanced markup extension braces, unclosed/unexpected/mismatched tags.
- `XAML010`: unknown XML namespace prefix.
- `AXAML001`: warning when WPF's `Visibility` is used in an Avalonia AXAML file (suggests `IsVisible`).
- `WPF001`: warning when Avalonia-only attributes (`Classes`, `x:CompileBindings`, `x:DataType`) are used in a WPF XAML file.

### Hover Documentation (`XamlHoverProvider`)
Shows descriptions, base types, value types, and allowed enum values for elements, properties, attached properties, directives, and markup extensions.

### Formatting (`XamlDocumentFormatter`)
Normalizes indentation while preserving XML declarations and refusing to rewrite malformed documents.

## Referenced Assembly Metadata Indexing (`XamlAssemblyMetadataIndex`)

`XamlAssemblyMetadataIndex` uses **`System.Reflection.Metadata`** (`PEReader` / `MetadataReader`) directly — with **zero extra NuGet dependencies** and without loading or executing any referenced assembly into the runtime:

- **Assembly discovery**: walks up from the XAML/AXAML file to locate `obj/project.assets.json` and resolves compile/runtime NuGet `.dll` references (e.g., `Avalonia.*`, `PresentationFramework`, `FluentAvalonia`, `Avalonia.Controls.DataGrid`, `MahApps.Metro`).
- **Namespace mapping**: reads assembly-level `[XmlnsDefinition(xmlNamespace, clrNamespace)]` attributes and supports `clr-namespace:...` and `using:...` declarations from the document.
- **Type & member extraction**: indexes public types, inheritance chains, instance properties, attached properties (`GetXxx` / `SetXxx` pairs), and enum values.
- **XML documentation**: reads sibling `.xml` documentation files next to each `.dll` to surface `<summary>` tooltips in completion details and hover popups.
- **Caching**: cached per project directory keyed by `(assetsLastWriteUtc, assetsLength)` and invalidated automatically after restore.

## Tests

Covered by `tests/NetStar.Tests/XamlPluginTests.cs`.
