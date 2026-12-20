using System.Text.Json;
using NetStar.Sdk;

namespace NetStar.Plugin.CSharp;

/// <summary>
/// Parser souboru <c>Properties/launchSettings.json</c> (kompatibilní s Riderem a Visual Studiem).
/// Podporuje komentáře a trailing commas v JSON.
/// </summary>
public static class LaunchSettingsParser
{
    private static readonly JsonDocumentOptions DocumentOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    public static IReadOnlyList<LaunchProfile> ParseFile(
        string launchSettingsPath,
        string? projectName = null,
        string? projectPath = null)
    {
        if (string.IsNullOrWhiteSpace(launchSettingsPath) || !File.Exists(launchSettingsPath))
        {
            return [];
        }

        try
        {
            var json = File.ReadAllText(launchSettingsPath);
            var projectDir = GetProjectDirectory(launchSettingsPath, projectPath);
            return ParseJson(json, launchSettingsPath, projectName, projectPath, projectDir);
        }
        catch
        {
            return [];
        }
    }

    public static IReadOnlyList<LaunchProfile> ParseJson(
        string json,
        string? sourceFilePath = null,
        string? projectName = null,
        string? projectPath = null,
        string? defaultWorkingDirectory = null)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json, DocumentOptions);
        }
        catch (JsonException)
        {
            return [];
        }

        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return [];
            }

            if (!TryGetPropertyCaseInsensitive(doc.RootElement, "profiles", out var profilesElement) ||
                profilesElement.ValueKind != JsonValueKind.Object)
            {
                return [];
            }

            var result = new List<LaunchProfile>();
            foreach (var profileProp in profilesElement.EnumerateObject())
            {
                if (profileProp.Value.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var profileName = profileProp.Name;
                var obj = profileProp.Value;

                var commandName = GetString(obj, "commandName") ?? "Project";
                var executablePath = GetString(obj, "executablePath");
                var commandLineArgs = GetString(obj, "commandLineArgs");
                var workingDirectory = GetString(obj, "workingDirectory") ?? defaultWorkingDirectory;
                var launchUrl = GetString(obj, "launchUrl");
                var launchBrowser = GetBool(obj, "launchBrowser");
                var applicationUrl = GetString(obj, "applicationUrl");
                var applicationUrls = ParseUrls(applicationUrl);
                var envVars = ParseEnvironmentVariables(obj);

                var idScope = !string.IsNullOrWhiteSpace(projectPath)
                    ? projectPath
                    : sourceFilePath ?? projectName ?? "default";

                result.Add(new LaunchProfile
                {
                    Id = $"{idScope}::{profileName}",
                    Name = profileName,
                    ProjectName = projectName,
                    ProjectPath = projectPath,
                    CommandName = commandName,
                    ExecutablePath = executablePath,
                    CommandLineArgs = commandLineArgs,
                    WorkingDirectory = workingDirectory,
                    ApplicationUrls = applicationUrls,
                    LaunchBrowser = launchBrowser,
                    LaunchUrl = launchUrl,
                    EnvironmentVariables = envVars,
                    SourceFilePath = sourceFilePath,
                    IsFromLaunchSettings = true
                });
            }

            return result;
        }
    }

    private static string? GetProjectDirectory(string launchSettingsPath, string? projectPath)
    {
        if (!string.IsNullOrWhiteSpace(projectPath))
        {
            return Path.GetDirectoryName(projectPath);
        }

        var propsDir = Path.GetDirectoryName(launchSettingsPath);
        if (string.IsNullOrWhiteSpace(propsDir))
        {
            return null;
        }

        return string.Equals(Path.GetFileName(propsDir), "Properties", StringComparison.OrdinalIgnoreCase)
            ? Path.GetDirectoryName(propsDir)
            : propsDir;
    }

    private static IReadOnlyList<string> ParseUrls(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return [];
        }

        return raw
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(u => !string.IsNullOrWhiteSpace(u))
            .ToArray();
    }

    private static IReadOnlyDictionary<string, string> ParseEnvironmentVariables(JsonElement profileObj)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!TryGetPropertyCaseInsensitive(profileObj, "environmentVariables", out var envElement) ||
            envElement.ValueKind != JsonValueKind.Object)
        {
            return result;
        }

        foreach (var prop in envElement.EnumerateObject())
        {
            var value = prop.Value.ValueKind switch
            {
                JsonValueKind.String => prop.Value.GetString(),
                JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => prop.Value.GetRawText(),
                _ => null
            };

            if (value is not null)
            {
                result[prop.Name] = value;
            }
        }

        return result;
    }

    private static string? GetString(JsonElement obj, string name)
    {
        if (TryGetPropertyCaseInsensitive(obj, name, out var el) && el.ValueKind == JsonValueKind.String)
        {
            return el.GetString();
        }

        return null;
    }

    private static bool GetBool(JsonElement obj, string name)
    {
        if (TryGetPropertyCaseInsensitive(obj, name, out var el))
        {
            if (el.ValueKind == JsonValueKind.True)
            {
                return true;
            }

            if (el.ValueKind == JsonValueKind.False)
            {
                return false;
            }
        }

        return false;
    }

    private static bool TryGetPropertyCaseInsensitive(JsonElement obj, string name, out JsonElement value)
    {
        if (obj.TryGetProperty(name, out value))
        {
            return true;
        }

        foreach (var prop in obj.EnumerateObject())
        {
            if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = prop.Value;
                return true;
            }
        }

        value = default;
        return false;
    }
}
