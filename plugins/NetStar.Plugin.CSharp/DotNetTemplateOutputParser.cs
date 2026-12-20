using System.Text.RegularExpressions;
using NetStar.Sdk;

namespace NetStar.Plugin.CSharp;

/// <summary>
/// Parses output from <c>dotnet new list --columns-all</c> and <c>dotnet new &lt;template&gt; --help</c>,
/// and builds safe CLI argument lists for <c>dotnet new</c>.
/// </summary>
public static partial class DotNetTemplateOutputParser
{
    public static IReadOnlyList<ProjectTemplateInfo> ParseTemplateList(
        string output,
        string providerId,
        bool includeItems = false)
    {
        if (string.IsNullOrWhiteSpace(output))
        {
            return [];
        }

        var lines = output.Replace("\r\n", "\n").Split('\n');
        var separatorIndex = -1;
        for (var i = 0; i < lines.Length; i++)
        {
            var trimmed = lines[i].Trim();
            if (trimmed.Length >= 10 && trimmed.All(c => c == '-' || c == ' ') && trimmed.Contains("---", StringComparison.Ordinal))
            {
                separatorIndex = i;
                break;
            }
        }

        if (separatorIndex <= 0)
        {
            return [];
        }

        var headerLine = lines[separatorIndex - 1];
        var separatorLine = lines[separatorIndex];
        var columns = ParseColumns(headerLine, separatorLine);
        if (columns.Count < 2)
        {
            return [];
        }

        var nameCol = FindColumn(columns, "Template Name");
        var shortCol = FindColumn(columns, "Short Name");
        var langCol = FindColumn(columns, "Language");
        var typeCol = FindColumn(columns, "Type");
        var authorCol = FindColumn(columns, "Author");
        var tagsCol = FindColumn(columns, "Tags");

        if (nameCol is null || shortCol is null)
        {
            return [];
        }

        var templates = new List<ProjectTemplateInfo>();
        for (var i = separatorIndex + 1; i < lines.Length; i++)
        {
            var line = lines[i];
            if (string.IsNullOrWhiteSpace(line))
            {
                if (templates.Count > 0)
                {
                    break;
                }

                continue;
            }

            var displayName = Slice(line, nameCol.Value).Trim();
            var rawShortName = Slice(line, shortCol.Value).Trim();
            if (string.IsNullOrWhiteSpace(displayName) || string.IsNullOrWhiteSpace(rawShortName))
            {
                continue;
            }

            var shortName = rawShortName.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)[0];
            var rawType = typeCol is not null ? Slice(line, typeCol.Value).Trim() : "project";
            var normalizedType = string.IsNullOrWhiteSpace(rawType) ? "project" : rawType.ToLowerInvariant();

            if (!includeItems && normalizedType != "project" && normalizedType != "solution")
            {
                continue;
            }

            var rawLang = langCol is not null ? Slice(line, langCol.Value).Trim() : string.Empty;
            var (defaultLang, availableLangs) = ParseLanguages(rawLang);
            var author = authorCol is not null ? NullIfEmpty(Slice(line, authorCol.Value).Trim()) : null;
            var rawTags = tagsCol is not null ? Slice(line, tagsCol.Value).Trim() : string.Empty;
            var tags = string.IsNullOrWhiteSpace(rawTags)
                ? []
                : rawTags.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

            templates.Add(new ProjectTemplateInfo
            {
                ProviderId = providerId,
                ShortName = shortName,
                DisplayName = displayName,
                Author = author,
                Language = defaultLang,
                Type = normalizedType,
                Tags = tags,
                AvailableLanguages = availableLangs
            });
        }

        return templates;
    }

    public static ProjectTemplateDetails ParseTemplateHelp(
        string output,
        ProjectTemplateInfo baseTemplate)
    {
        if (string.IsNullOrWhiteSpace(output))
        {
            return new ProjectTemplateDetails(baseTemplate, []);
        }

        var lines = output.Replace("\r\n", "\n").Split('\n');
        var author = baseTemplate.Author;
        var description = baseTemplate.Description;
        var displayName = baseTemplate.DisplayName;

        var firstLine = lines.FirstOrDefault(l => !string.IsNullOrWhiteSpace(l))?.Trim();
        if (!string.IsNullOrWhiteSpace(firstLine) &&
            !firstLine.StartsWith("Author:", StringComparison.OrdinalIgnoreCase) &&
            !firstLine.StartsWith("Description:", StringComparison.OrdinalIgnoreCase) &&
            !firstLine.StartsWith("Usage:", StringComparison.OrdinalIgnoreCase) &&
            displayName.EndsWith("...", StringComparison.Ordinal))
        {
            var cleaned = firstLine;
            if (!string.IsNullOrWhiteSpace(baseTemplate.Language) &&
                cleaned.EndsWith($"({baseTemplate.Language})", StringComparison.OrdinalIgnoreCase))
            {
                cleaned = cleaned[..^($"({baseTemplate.Language})".Length)].Trim();
            }

            if (cleaned.Length > 0)
            {
                displayName = cleaned;
            }
        }

        var descriptionLines = new List<string>();
        var inDescription = false;
        var optionsStartIndex = -1;

        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            var trimmed = line.Trim();

            if (trimmed.Equals("Template options:", StringComparison.OrdinalIgnoreCase))
            {
                optionsStartIndex = i + 1;
                break;
            }

            if (trimmed.StartsWith("Author:", StringComparison.OrdinalIgnoreCase))
            {
                author = NullIfEmpty(trimmed["Author:".Length..].Trim()) ?? author;
                inDescription = false;
                continue;
            }

            if (trimmed.StartsWith("Description:", StringComparison.OrdinalIgnoreCase))
            {
                descriptionLines.Add(trimmed["Description:".Length..].Trim());
                inDescription = true;
                continue;
            }

            if (inDescription)
            {
                if (string.IsNullOrWhiteSpace(trimmed) || trimmed.StartsWith("Usage:", StringComparison.OrdinalIgnoreCase))
                {
                    inDescription = false;
                }
                else
                {
                    descriptionLines.Add(trimmed);
                }
            }
        }

        if (descriptionLines.Count > 0)
        {
            description = string.Join(" ", descriptionLines);
        }

        var options = optionsStartIndex >= 0
            ? ParseTemplateOptions(lines, optionsStartIndex)
            : [];

        var updatedTemplate = baseTemplate with
        {
            DisplayName = displayName,
            Author = author,
            Description = description
        };

        return new ProjectTemplateDetails(updatedTemplate, options);
    }

    public static IReadOnlyList<string> BuildCreateArguments(
        ProjectCreationRequest request,
        IReadOnlyList<ProjectTemplateOption>? optionDefinitions = null)
    {
        ArgumentNullException.ThrowIfNull(request);

        var args = new List<string>
        {
            "new",
            request.TemplateShortName,
            "-n",
            request.Name,
            "-o",
            request.OutputDirectory
        };

        if (!string.IsNullOrWhiteSpace(request.Language))
        {
            args.Add("-lang");
            args.Add(request.Language);
        }

        var optionLookup = optionDefinitions?
            .ToDictionary(o => o.Name, StringComparer.OrdinalIgnoreCase);

        foreach (var (optionName, rawValue) in request.OptionValues)
        {
            if (string.IsNullOrWhiteSpace(optionName) || rawValue is null)
            {
                continue;
            }

            ProjectTemplateOption? def = null;
            optionLookup?.TryGetValue(optionName, out def);

            if (def?.Type == ProjectTemplateOptionType.Bool)
            {
                if (bool.TryParse(rawValue, out var boolVal))
                {
                    var defaultIsTrue = bool.TryParse(def.DefaultValue, out var d) && d;
                    if (boolVal)
                    {
                        args.Add(optionName);
                    }
                    else if (defaultIsTrue)
                    {
                        args.Add(optionName);
                        args.Add("false");
                    }
                }

                continue;
            }

            var value = rawValue.Trim();
            if (value.Length == 0)
            {
                continue;
            }

            if (def is not null &&
                !string.IsNullOrEmpty(def.DefaultValue) &&
                string.Equals(value, def.DefaultValue, StringComparison.Ordinal))
            {
                continue;
            }

            args.Add(optionName);
            args.Add(value);
        }

        return args;
    }

    private static List<ProjectTemplateOption> ParseTemplateOptions(string[] lines, int startIndex)
    {
        var blocks = new List<(string Header, List<string> Body, int BodyIndent)>();
        var currentHeader = string.Empty;
        var currentBody = new List<string>();
        var currentBodyIndent = 0;

        for (var i = startIndex; i < lines.Length; i++)
        {
            var line = lines[i];
            var trimmed = line.Trim();

            if (string.IsNullOrWhiteSpace(trimmed))
            {
                continue;
            }

            // Footer section like "To see help for other template languages..."
            if (!line.StartsWith(' ') && !line.StartsWith('\t'))
            {
                break;
            }

            var match = OptionLineRegex().Match(line);
            if (match.Success && LeadingSpaces(line) == 2)
            {
                if (!string.IsNullOrEmpty(currentHeader))
                {
                    blocks.Add((currentHeader, currentBody, currentBodyIndent));
                }

                currentHeader = match.Groups["flag"].Value.Trim();
                var rest = match.Groups["rest"].Value;
                currentBody = [];
                currentBodyIndent = line.Length - rest.Length;
                if (!string.IsNullOrWhiteSpace(rest))
                {
                    currentBody.Add(new string(' ', currentBodyIndent) + rest.TrimEnd());
                }
            }
            else if (!string.IsNullOrEmpty(currentHeader))
            {
                // Continuation of the option description, type, choice list, or wrapped placeholder `<arg>`.
                var leading = LeadingSpaces(line);
                if (currentBodyIndent > 0 && leading >= currentBodyIndent - 2)
                {
                    currentBody.Add(line.TrimEnd());
                }
                else if (trimmed.StartsWith('<') && line.Contains("  ", StringComparison.Ordinal))
                {
                    // Example: "  <susi-policy-id>                       this project (use with..."
                    var afterPlaceholder = PlaceholderContinuationRegex().Match(line);
                    if (afterPlaceholder.Success)
                    {
                        var pad = afterPlaceholder.Groups["rest"].Index;
                        currentBody.Add(new string(' ', pad) + afterPlaceholder.Groups["rest"].Value.TrimEnd());
                    }
                }
                else
                {
                    currentBody.Add(line.TrimEnd());
                }
            }
        }

        if (!string.IsNullOrEmpty(currentHeader))
        {
            blocks.Add((currentHeader, currentBody, currentBodyIndent));
        }

        var options = new List<ProjectTemplateOption>();
        foreach (var (header, body, bodyIndent) in blocks)
        {
            var (shortName, longName) = ParseFlagNames(header);
            if (string.IsNullOrWhiteSpace(longName))
            {
                continue;
            }

            var descriptionParts = new List<string>();
            var choices = new List<ProjectTemplateOptionChoice>();
            var type = ProjectTemplateOptionType.Text;
            string? defaultValue = null;

            var inChoices = false;
            var inDefault = false;
            var choicesBaseIndent = -1;

            foreach (var rawLine in body)
            {
                var lineIndent = LeadingSpaces(rawLine);
                var text = rawLine.Trim();
                if (text.Length == 0)
                {
                    continue;
                }

                if (text.StartsWith("Type:", StringComparison.OrdinalIgnoreCase))
                {
                    inChoices = false;
                    inDefault = false;
                    var typeStr = text["Type:".Length..].Trim().ToLowerInvariant();
                    type = typeStr switch
                    {
                        "bool" or "boolean" => ProjectTemplateOptionType.Bool,
                        "choice" => ProjectTemplateOptionType.Choice,
                        "int" or "integer" => ProjectTemplateOptionType.Integer,
                        _ => ProjectTemplateOptionType.Text
                    };
                    if (type == ProjectTemplateOptionType.Choice)
                    {
                        inChoices = true;
                        choicesBaseIndent = -1;
                    }

                    continue;
                }

                if (text.StartsWith("Default:", StringComparison.OrdinalIgnoreCase))
                {
                    inChoices = false;
                    inDefault = true;
                    defaultValue = text["Default:".Length..].Trim();
                    continue;
                }

                if (inDefault)
                {
                    defaultValue = string.IsNullOrEmpty(defaultValue) ? text : defaultValue + text;
                    continue;
                }

                if (inChoices)
                {
                    if (choicesBaseIndent < 0)
                    {
                        choicesBaseIndent = lineIndent;
                    }

                    if (lineIndent == choicesBaseIndent)
                    {
                        var choiceMatch = ChoiceLineRegex().Match(text);
                        if (choiceMatch.Success)
                        {
                            var val = choiceMatch.Groups["val"].Value.Trim();
                            var desc = NullIfEmpty(choiceMatch.Groups["desc"].Value.Trim());
                            choices.Add(new ProjectTemplateOptionChoice(val, desc));
                            continue;
                        }
                    }
                    else if (choices.Count > 0 && lineIndent > choicesBaseIndent)
                    {
                        var last = choices[^1];
                        choices[^1] = last with
                        {
                            Description = string.IsNullOrEmpty(last.Description)
                                ? text
                                : $"{last.Description} {text}"
                        };
                        continue;
                    }
                }

                if (descriptionParts.Count == 0 || lineIndent >= Math.Max(0, bodyIndent - 2))
                {
                    descriptionParts.Add(text);
                }
            }

            options.Add(new ProjectTemplateOption
            {
                Name = longName,
                ShortName = shortName,
                DisplayName = BuildDisplayName(longName),
                Description = string.Join(" ", descriptionParts),
                Type = type,
                DefaultValue = NullIfEmpty(defaultValue),
                Choices = choices
            });
        }

        return options;
    }

    private static (string? ShortName, string LongName) ParseFlagNames(string header)
    {
        // Remove placeholder like <choice> or <sln|slnx>
        var cleaned = PlaceholderStripRegex().Replace(header, string.Empty).Trim();
        var parts = cleaned.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        string? shortName = null;
        string? longName = null;
        foreach (var part in parts)
        {
            if (part.StartsWith("--", StringComparison.Ordinal))
            {
                longName ??= part;
            }
            else if (part.StartsWith('-'))
            {
                shortName ??= part;
            }
        }

        return (shortName, longName ?? shortName ?? string.Empty);
    }

    private static string BuildDisplayName(string flagName)
    {
        var raw = flagName.TrimStart('-').Replace('-', ' ');
        if (raw.Length == 0)
        {
            return flagName;
        }

        // Insert spaces in camelCase flags like langVersion -> lang Version
        var spaced = CamelCaseRegex().Replace(raw, "$1 $2");
        return char.ToUpperInvariant(spaced[0]) + spaced[1..];
    }

    private static (string? DefaultLanguage, IReadOnlyList<string> AvailableLanguages) ParseLanguages(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return (null, []);
        }

        var parts = raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        string? defaultLang = null;
        var list = new List<string>();
        foreach (var part in parts)
        {
            var isDefault = part.StartsWith('[') && part.EndsWith(']');
            var clean = part.Trim('[', ']', ' ');
            if (clean.Length == 0)
            {
                continue;
            }

            list.Add(clean);
            if (isDefault)
            {
                defaultLang = clean;
            }
        }

        defaultLang ??= list.FirstOrDefault();
        return (defaultLang, list);
    }

    private static List<(string Header, int Start, int Length)> ParseColumns(string headerLine, string separatorLine)
    {
        var result = new List<(string, int, int)>();
        var i = 0;
        while (i < separatorLine.Length)
        {
            while (i < separatorLine.Length && separatorLine[i] != '-')
            {
                i++;
            }

            if (i >= separatorLine.Length)
            {
                break;
            }

            var start = i;
            while (i < separatorLine.Length && separatorLine[i] == '-')
            {
                i++;
            }

            var length = i - start;
            var header = start < headerLine.Length
                ? headerLine.Substring(start, Math.Min(length, headerLine.Length - start)).Trim()
                : string.Empty;
            result.Add((header, start, length));
        }

        return result;
    }

    private static (string Header, int Start, int Length)? FindColumn(
        List<(string Header, int Start, int Length)> columns,
        string name)
    {
        foreach (var col in columns)
        {
            if (string.Equals(col.Header, name, StringComparison.OrdinalIgnoreCase))
            {
                return col;
            }
        }

        return null;
    }

    private static string Slice(string line, (string Header, int Start, int Length) col)
    {
        if (col.Start >= line.Length)
        {
            return string.Empty;
        }

        var len = Math.Min(col.Length, line.Length - col.Start);
        return line.Substring(col.Start, len);
    }

    private static int LeadingSpaces(string line)
    {
        var count = 0;
        while (count < line.Length && line[count] == ' ')
        {
            count++;
        }

        return count;
    }

    private static string? NullIfEmpty(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value;

    [GeneratedRegex(@"^  (?<flag>-[^\s]+(?:,\s*--[^\s]+)?(?:\s+<[^>]+>)?)(?:\s{2,}(?<rest>.*))?$")]
    private static partial Regex OptionLineRegex();

    [GeneratedRegex(@"^\s+<[^>]+>\s{2,}(?<rest>.*)$")]
    private static partial Regex PlaceholderContinuationRegex();

    [GeneratedRegex(@"^(?<val>\S+)(?:\s{2,}(?<desc>.*))?$")]
    private static partial Regex ChoiceLineRegex();

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex PlaceholderStripRegex();

    [GeneratedRegex(@"([a-z0-9])([A-Z])")]
    private static partial Regex CamelCaseRegex();
}
