# Project and Solution Templates

NetStar supports plugin-contributed project and solution templates through a language-agnostic contract in `NetStar.Sdk`. The built-in C# plugin (`NetStar.Plugin.CSharp`) exposes all installed .NET SDK templates and their full CLI options via `dotnet new`.

## SDK Contract (`NetStar.Sdk`)

Defined in `src/NetStar.Sdk/IProjectTemplateProvider.cs`:

- `IProjectTemplateProvider` — implemented by plugins that supply templates:
  - `ListTemplatesAsync(CancellationToken)` — returns `IReadOnlyList<ProjectTemplateInfo>`.
  - `GetTemplateDetailsAsync(string shortName, string? language, CancellationToken)` — returns `ProjectTemplateDetails` containing the full template description and all `ProjectTemplateOption` entries.
  - `CreateAsync(ProjectCreationRequest, CancellationToken)` — creates the project or solution and returns `ProjectCreationResult`.
- `ProjectTemplateOption` — describes a template option (`Name`, `ShortName`, `DisplayName`, `Description`, `Type`, `DefaultValue`, `Choices`, `IsRequired`).
- `ProjectTemplateOptionType` — `Text`, `Bool`, `Choice`, or `Integer`.
- `IPluginContext.RegisterProjectTemplateProvider(IProjectTemplateProvider)` — default interface method used by plugins to register their template provider during `Initialize`.

## Core Registry (`NetStar.Core`)

`ProjectTemplateService` (`src/NetStar.Core/Workspace/ProjectTemplateService.cs`) aggregates all registered `IProjectTemplateProvider` instances ordered by `Priority`. It isolates failures during template discovery so one failing provider does not prevent other plugins' templates from appearing in the wizard.

## C# Plugin Provider (`NetStar.Plugin.CSharp`)

- `DotNetProjectTemplateProvider` (`plugins/NetStar.Plugin.CSharp/DotNetProjectTemplateProvider.cs`):
  - Queries `dotnet new list --columns-all` to discover installed `project` and `solution` templates (item templates are filtered out).
  - Queries `dotnet new <shortName> --help [--language <lang>]` to load the template description and every configurable option.
  - Instantiates projects via `dotnet new` using `ProcessStartInfo.ArgumentList` (no shell interpolation).
  - When `CreateSolution` is enabled for a project template, creates a solution with `dotnet new sln` in the parent directory and adds the generated project via `dotnet sln add`.
  - Caches discovered template lists and option metadata in memory for the session.
- `DotNetTemplateOutputParser` (`plugins/NetStar.Plugin.CSharp/DotNetTemplateOutputParser.cs`):
  - Slices `dotnet new list --columns-all` rows using the dashed separator column positions so empty columns (such as `Language` for `sln`) parse reliably.
  - Parses `Template options:` including multi-line headers, wrapped descriptions, `Type: choice | bool | text | integer`, choice lists with descriptions, and wrapped `Default:` values.
  - Builds minimal, safe `dotnet new` argument lists omitting options that match their defaults.

## New Project Wizard UI (`NetStar.Avalonia`)

`NewProjectWizardWindow` (`src/NetStar.Avalonia/Views/NewProjectWizardWindow.axaml`) provides a two-step shadcn-styled wizard accessible from:

- **Welcome Window** — *Create new project / solution* action card.
- **Main Window** — **File → New Project or Solution...**.

### Steps
1. **Template**: Search by name, short name, description, or tag; filter by type (`All types` / `Projects` / `Solutions`) and language; inspect template metadata in the preview card.
2. **Configure & Options**: Set project name, target directory, language (for multi-language templates), optional wrapping solution file, and configure every option returned by `GetTemplateDetailsAsync` (dynamically rendered as `CheckBox`, `ComboBox`, or `TextBox` with an inline option filter).

All styling uses semantic `{DynamicResource Theme.*}` tokens.
