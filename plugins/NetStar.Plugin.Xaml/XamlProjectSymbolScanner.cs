using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace NetStar.Plugin.Xaml;

public sealed record CSharpMemberHint(string Name, string TypeName, bool IsCommand = false);

/// <summary>
/// Lightweight, dependency-free scanner that discovers public properties and commands
/// from C# ViewModel files near a XAML/AXAML document so <c>{Binding ...}</c> can suggest real members.
/// </summary>
public static partial class XamlProjectSymbolScanner
{
    private static readonly ConcurrentDictionary<string, (DateTime UtcTicks, IReadOnlyList<CSharpMemberHint> Members)> Cache =
        new(StringComparer.OrdinalIgnoreCase);

    [GeneratedRegex(@"\b(?:public|internal)\s+(?:sealed\s+|abstract\s+|partial\s+|static\s+)*(?:class|record|struct|interface)\s+([A-Za-z_]\w*)", RegexOptions.Multiline)]
    private static partial Regex TypeDeclRegex();

    [GeneratedRegex(@"^\s*public\s+(?:virtual\s+|override\s+|required\s+|new\s+|static\s+)*([A-Za-z_][\w<>\[\]?.,\s]*?)\s+([A-Za-z_]\w*)\s*(?:\{|=>)", RegexOptions.Multiline)]
    private static partial Regex PropertyDeclRegex();

    [GeneratedRegex(@"\[(?:RelayCommand|ObservableProperty)\b[^\]]*\]\s*(?:public|private|protected|internal)?\s*(?:async\s+)?([A-Za-z_][\w<>\[\]?.,]*)\s+([A-Za-z_]\w*)", RegexOptions.Multiline)]
    private static partial Regex CommunityToolkitRegex();

    public static IReadOnlyList<CSharpMemberHint> FindMembersForType(string? xamlFilePath, string typeName)
    {
        if (string.IsNullOrWhiteSpace(xamlFilePath) || string.IsNullOrWhiteSpace(typeName))
        {
            return [];
        }

        // Strip namespace prefix like "vm:MainViewModel" -> "MainViewModel"
        var colon = typeName.IndexOf(':');
        var shortName = colon >= 0 ? typeName[(colon + 1)..].Trim() : typeName.Trim();
        var dot = shortName.LastIndexOf('.');
        if (dot >= 0)
        {
            shortName = shortName[(dot + 1)..];
        }

        if (string.IsNullOrWhiteSpace(shortName))
        {
            return [];
        }

        var searchRoot = FindProjectRoot(Path.GetDirectoryName(xamlFilePath));
        if (searchRoot is null || !Directory.Exists(searchRoot))
        {
            return [];
        }

        var results = new List<CSharpMemberHint>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        try
        {
            foreach (var csFile in EnumerateSourceFiles(searchRoot, limit: 200))
            {
                var fileName = Path.GetFileNameWithoutExtension(csFile);
                // Fast path: check files matching type name first or read small files
                if (!fileName.Contains(shortName, StringComparison.OrdinalIgnoreCase) &&
                    !fileName.Contains("ViewModel", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var members = ExtractMembersFromFile(csFile, shortName);
                foreach (var member in members)
                {
                    if (seen.Add(member.Name))
                    {
                        results.Add(member);
                    }
                }
            }
        }
        catch
        {
            // Ignore IO errors during opportunistic completion scanning.
        }

        return results;
    }

    public static IReadOnlyList<CSharpMemberHint> ExtractMembersFromSource(string csharpSource, string shortTypeName)
    {
        if (string.IsNullOrEmpty(csharpSource) || string.IsNullOrEmpty(shortTypeName))
        {
            return [];
        }

        var hasType = TypeDeclRegex().Matches(csharpSource)
            .Any(m => m.Groups[1].Value.Equals(shortTypeName, StringComparison.Ordinal));
        if (!hasType)
        {
            return [];
        }

        var members = new List<CSharpMemberHint>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (Match match in PropertyDeclRegex().Matches(csharpSource))
        {
            var type = match.Groups[1].Value.Trim();
            var name = match.Groups[2].Value.Trim();
            if (name is "if" or "for" or "foreach" or "while" or "switch" or "using" or "return" or "class" or "get" or "set")
            {
                continue;
            }

            if (type.StartsWith("class ", StringComparison.Ordinal) || type.StartsWith("record ", StringComparison.Ordinal))
            {
                continue;
            }

            var isCmd = type.Contains("Command", StringComparison.Ordinal);
            if (seen.Add(name))
            {
                members.Add(new CSharpMemberHint(name, type, isCmd));
            }
        }

        // CommunityToolkit.Mvvm attributes: [ObservableProperty] private string _title; / [RelayCommand] private void Save()
        foreach (Match match in CommunityToolkitRegex().Matches(csharpSource))
        {
            var full = match.Value;
            var rawName = match.Groups[2].Value.Trim();
            if (full.Contains("ObservableProperty", StringComparison.Ordinal))
            {
                var propName = rawName.TrimStart('_');
                if (propName.Length > 0)
                {
                    propName = char.ToUpperInvariant(propName[0]) + propName[1..];
                    if (seen.Add(propName))
                    {
                        members.Add(new CSharpMemberHint(propName, match.Groups[1].Value.Trim()));
                    }
                }
            }
            else if (full.Contains("RelayCommand", StringComparison.Ordinal))
            {
                var cmdName = rawName.EndsWith("Async", StringComparison.Ordinal)
                    ? rawName[..^5] + "Command"
                    : rawName + "Command";
                if (seen.Add(cmdName))
                {
                    members.Add(new CSharpMemberHint(cmdName, "IRelayCommand", IsCommand: true));
                }
            }
        }

        return members;
    }

    private static IReadOnlyList<CSharpMemberHint> ExtractMembersFromFile(string csFile, string shortTypeName)
    {
        var lastWrite = File.GetLastWriteTimeUtc(csFile);
        var key = csFile + "::" + shortTypeName;
        if (Cache.TryGetValue(key, out var cached) && cached.UtcTicks == lastWrite)
        {
            return cached.Members;
        }

        var text = File.ReadAllText(csFile);
        var members = ExtractMembersFromSource(text, shortTypeName);
        Cache[key] = (lastWrite, members);
        return members;
    }

    private static string? FindProjectRoot(string? startDir)
    {
        var dir = startDir;
        var depth = 0;
        while (!string.IsNullOrEmpty(dir) && depth < 6)
        {
            if (Directory.EnumerateFiles(dir, "*.csproj").Any())
            {
                return dir;
            }

            dir = Path.GetDirectoryName(dir);
            depth++;
        }

        return startDir;
    }

    private static IEnumerable<string> EnumerateSourceFiles(string root, int limit)
    {
        var count = 0;
        var stack = new Stack<string>();
        stack.Push(root);

        while (stack.Count > 0 && count < limit)
        {
            var current = stack.Pop();
            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(current, "*.cs");
            }
            catch
            {
                continue;
            }

            foreach (var file in files)
            {
                yield return file;
                if (++count >= limit)
                {
                    yield break;
                }
            }

            IEnumerable<string> subDirs;
            try
            {
                subDirs = Directory.EnumerateDirectories(current);
            }
            catch
            {
                continue;
            }

            foreach (var sub in subDirs)
            {
                var name = Path.GetFileName(sub);
                if (name.Equals("bin", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("obj", StringComparison.OrdinalIgnoreCase) ||
                    name.StartsWith('.'))
                {
                    continue;
                }

                stack.Push(sub);
            }
        }
    }
}
