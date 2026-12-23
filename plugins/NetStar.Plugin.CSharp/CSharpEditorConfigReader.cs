namespace NetStar.Plugin.CSharp;

/// <summary>
/// Lightweight <c>.editorconfig</c> reader supporting C# clean-code severity overrides
/// (<c>dotnet_diagnostic.&lt;ID&gt;.severity = none|silent|suggestion|warning|error</c>),
/// <c>csharp_style_namespace_declarations</c>, <c>csharp_style_var_*</c>, and <c>indent_size</c>.
/// </summary>
public sealed class CSharpEditorConfigSettings
{
    public bool? PreferFileScopedNamespace { get; init; }
    public bool? PreferVar { get; init; }
    public int? IndentSize { get; init; }
    public IReadOnlyDictionary<string, string> DiagnosticSeverities { get; init; } =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    public bool IsDiagnosticDisabled(string diagnosticId) =>
        DiagnosticSeverities.TryGetValue(diagnosticId, out var sev) &&
        string.Equals(sev, "none", StringComparison.OrdinalIgnoreCase);

    public static CSharpEditorConfigSettings LoadForFile(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !Path.IsPathRooted(filePath))
        {
            return new CSharpEditorConfigSettings();
        }

        var configs = new List<string>();
        var dir = Path.GetDirectoryName(Path.GetFullPath(filePath));
        while (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
        {
            var candidate = Path.Combine(dir, ".editorconfig");
            if (File.Exists(candidate))
            {
                configs.Add(candidate);
                try
                {
                    var text = File.ReadAllText(candidate);
                    if (text.Contains("root = true", StringComparison.OrdinalIgnoreCase) ||
                        text.Contains("root=true", StringComparison.OrdinalIgnoreCase))
                    {
                        break;
                    }
                }
                catch
                {
                    // Ignore unreadable config.
                }
            }

            dir = Path.GetDirectoryName(dir);
        }

        if (configs.Count == 0)
        {
            return new CSharpEditorConfigSettings();
        }

        // Apply from outermost root config down to innermost directory config.
        configs.Reverse();
        bool? preferFileScoped = null;
        bool? preferVar = null;
        int? indentSize = null;
        var severities = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var path in configs)
        {
            string[] lines;
            try
            {
                lines = File.ReadAllLines(path);
            }
            catch
            {
                continue;
            }

            var appliesToCs = true;
            foreach (var raw in lines)
            {
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith('#') || line.StartsWith(';'))
                {
                    continue;
                }

                if (line.StartsWith('[') && line.EndsWith(']'))
                {
                    var section = line[1..^1].Trim();
                    appliesToCs = section is "*" ||
                                  section.Contains("*.cs", StringComparison.OrdinalIgnoreCase) ||
                                  section.Contains(".cs}", StringComparison.OrdinalIgnoreCase);
                    continue;
                }

                if (!appliesToCs)
                {
                    continue;
                }

                var eq = line.IndexOf('=');
                if (eq <= 0)
                {
                    continue;
                }

                var key = line[..eq].Trim();
                var value = line[(eq + 1)..].Trim();
                var colon = value.IndexOf(':');
                if (colon >= 0)
                {
                    value = value[..colon].Trim();
                }

                if (key.Equals("csharp_style_namespace_declarations", StringComparison.OrdinalIgnoreCase))
                {
                    preferFileScoped = value.Equals("file_scoped", StringComparison.OrdinalIgnoreCase);
                }
                else if (key.Equals("csharp_style_var_for_built_in_types", StringComparison.OrdinalIgnoreCase) ||
                         key.Equals("csharp_style_var_when_type_is_apparent", StringComparison.OrdinalIgnoreCase))
                {
                    preferVar = value.Equals("true", StringComparison.OrdinalIgnoreCase);
                }
                else if (key.Equals("indent_size", StringComparison.OrdinalIgnoreCase) &&
                         int.TryParse(value, out var parsedIndent) && parsedIndent is >= 1 and <= 16)
                {
                    indentSize = parsedIndent;
                }
                else if (key.StartsWith("dotnet_diagnostic.", StringComparison.OrdinalIgnoreCase) &&
                         key.EndsWith(".severity", StringComparison.OrdinalIgnoreCase))
                {
                    var id = key["dotnet_diagnostic.".Length..^".severity".Length];
                    if (!string.IsNullOrWhiteSpace(id))
                    {
                        severities[id] = value;
                    }
                }
            }
        }

        return new CSharpEditorConfigSettings
        {
            PreferFileScopedNamespace = preferFileScoped,
            PreferVar = preferVar,
            IndentSize = indentSize,
            DiagnosticSeverities = severities
        };
    }
}
