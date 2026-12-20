using System.Diagnostics;
using System.Xml.Linq;
using NetStar.Sdk;

namespace NetStar.Plugin.CSharp;

/// <summary>
/// Launch provider pro .NET / C# řešení a projekty.
/// Načítá profily z <c>Properties/launchSettings.json</c>, syntetizuje výchozí profily
/// pro spustitelné projekty a spouští <c>dotnet build</c> / <c>dotnet run</c> / executable profily.
/// </summary>
public sealed class DotNetLaunchProvider : ILaunchProvider
{
    private static readonly HashSet<string> IgnoredDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        "bin", "obj", ".git", ".ns", ".vs", ".idea", "node_modules"
    };

    private readonly object _processSync = new();
    private Process? _activeProcess;

    public string Id => "netstar.plugin.csharp.launch";
    public int Priority => 100;

    public bool CanHandle(string workspaceRoot)
    {
        if (string.IsNullOrWhiteSpace(workspaceRoot) || !Directory.Exists(workspaceRoot))
        {
            return false;
        }

        return EnumerateFilesSafe(workspaceRoot, ".sln").Any() ||
               EnumerateFilesSafe(workspaceRoot, ".csproj").Any();
    }

    public Task<IReadOnlyList<LaunchProfile>> DiscoverProfilesAsync(
        string workspaceRoot,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(workspaceRoot) || !Directory.Exists(workspaceRoot))
        {
            return Task.FromResult<IReadOnlyList<LaunchProfile>>([]);
        }

        var fromLaunchSettings = new List<LaunchProfile>();
        var defaults = new List<LaunchProfile>();

        foreach (var csprojPath in EnumerateFilesSafe(workspaceRoot, ".csproj").OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            cancellationToken.ThrowIfCancellationRequested();

            var projectName = Path.GetFileNameWithoutExtension(csprojPath);
            var projectDir = Path.GetDirectoryName(csprojPath) ?? workspaceRoot;
            var launchSettingsPath = Path.Combine(projectDir, "Properties", "launchSettings.json");

            if (File.Exists(launchSettingsPath))
            {
                var parsed = LaunchSettingsParser.ParseFile(launchSettingsPath, projectName, csprojPath);
                if (parsed.Count > 0)
                {
                    fromLaunchSettings.AddRange(parsed);
                    continue;
                }
            }

            if (IsRunnableProject(csprojPath))
            {
                defaults.Add(new LaunchProfile
                {
                    Id = $"{csprojPath}::{projectName}",
                    Name = projectName,
                    ProjectName = projectName,
                    ProjectPath = csprojPath,
                    CommandName = "Project",
                    WorkingDirectory = projectDir,
                    IsFromLaunchSettings = false
                });
            }
        }

        var combined = new List<LaunchProfile>(fromLaunchSettings.Count + defaults.Count);
        combined.AddRange(fromLaunchSettings);
        combined.AddRange(defaults);
        return Task.FromResult<IReadOnlyList<LaunchProfile>>(combined);
    }

    public Task<bool> BuildAsync(
        string workspaceRoot,
        LaunchProfile? profile,
        Action<LaunchOutputLine> output,
        CancellationToken cancellationToken = default)
    {
        var target = ResolveBuildTarget(workspaceRoot, profile);
        if (string.IsNullOrWhiteSpace(target))
        {
            output(new LaunchOutputLine("No .sln or .csproj file found to build.", true));
            return Task.FromResult(false);
        }

        var psi = new ProcessStartInfo
        {
            FileName = "dotnet",
            Arguments = $"build \"{target}\" --nologo",
            WorkingDirectory = workspaceRoot,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        output(new LaunchOutputLine($"> dotnet {psi.Arguments}"));
        return RunProcessAsync(psi, output, cancellationToken);
    }

    public Task<bool> RunAsync(
        string workspaceRoot,
        LaunchProfile profile,
        Action<LaunchOutputLine> output,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);

        ProcessStartInfo psi;
        if (string.Equals(profile.CommandName, "Project", StringComparison.OrdinalIgnoreCase))
        {
            var projectPath = profile.ProjectPath ?? EnumerateFilesSafe(workspaceRoot, ".csproj").FirstOrDefault();
            if (string.IsNullOrWhiteSpace(projectPath))
            {
                output(new LaunchOutputLine("Launch profile does not specify a .csproj path.", true));
                return Task.FromResult(false);
            }

            var args = $"run --project \"{projectPath}\" --no-build --no-launch-profile";
            if (!string.IsNullOrWhiteSpace(profile.CommandLineArgs))
            {
                args += $" -- {profile.CommandLineArgs}";
            }

            psi = new ProcessStartInfo
            {
                FileName = "dotnet",
                Arguments = args,
                WorkingDirectory = ResolveWorkingDirectory(profile.WorkingDirectory, Path.GetDirectoryName(projectPath), workspaceRoot),
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
        }
        else if (string.Equals(profile.CommandName, "Executable", StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(profile.ExecutablePath))
            {
                output(new LaunchOutputLine($"Executable profile '{profile.Name}' is missing 'executablePath'.", true));
                return Task.FromResult(false);
            }

            psi = new ProcessStartInfo
            {
                FileName = profile.ExecutablePath,
                Arguments = profile.CommandLineArgs ?? string.Empty,
                WorkingDirectory = ResolveWorkingDirectory(profile.WorkingDirectory, Path.GetDirectoryName(profile.ProjectPath), workspaceRoot),
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
        }
        else
        {
            output(new LaunchOutputLine(
                $"Command name '{profile.CommandName}' in profile '{profile.Name}' is not supported on this platform.",
                true));
            return Task.FromResult(false);
        }

        foreach (var (key, value) in profile.EnvironmentVariables)
        {
            psi.Environment[key] = value;
        }

        if (profile.ApplicationUrls.Count > 0 && !HasEnvVarCaseInsensitive(psi.Environment, "ASPNETCORE_URLS"))
        {
            psi.Environment["ASPNETCORE_URLS"] = string.Join(';', profile.ApplicationUrls);
        }

        output(new LaunchOutputLine($"> {psi.FileName} {psi.Arguments}"));
        if (profile.ApplicationUrls.Count > 0)
        {
            output(new LaunchOutputLine($"URLs: {string.Join(", ", profile.ApplicationUrls)}"));
        }

        return RunProcessAsync(psi, output, cancellationToken);
    }

    public Task StopAsync(CancellationToken cancellationToken = default)
    {
        Process? proc;
        lock (_processSync)
        {
            proc = _activeProcess;
        }

        if (proc is not null)
        {
            TryKillProcess(proc);
        }

        return Task.CompletedTask;
    }

    public static bool IsRunnableProject(string csprojPath)
    {
        try
        {
            var doc = XDocument.Load(csprojPath);
            var root = doc.Root;
            if (root is null)
            {
                return false;
            }

            var sdkAttr = root.Attribute("Sdk")?.Value ?? string.Empty;
            if (sdkAttr.Contains("Microsoft.NET.Sdk.Web", StringComparison.OrdinalIgnoreCase) ||
                sdkAttr.Contains("Microsoft.NET.Sdk.Worker", StringComparison.OrdinalIgnoreCase) ||
                sdkAttr.Contains("Microsoft.NET.Sdk.BlazorWebAssembly", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            var outputType = root.Descendants()
                .FirstOrDefault(e => string.Equals(e.Name.LocalName, "OutputType", StringComparison.OrdinalIgnoreCase))
                ?.Value
                ?.Trim();

            return string.Equals(outputType, "Exe", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(outputType, "WinExe", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private async Task<bool> RunProcessAsync(
        ProcessStartInfo psi,
        Action<LaunchOutputLine> output,
        CancellationToken cancellationToken)
    {
        using var process = new Process { StartInfo = psi, EnableRaisingEvents = true };

        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data is not null)
            {
                output(new LaunchOutputLine(e.Data, IsError: false));
            }
        };

        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is not null)
            {
                output(new LaunchOutputLine(e.Data, IsError: true));
            }
        };

        if (!process.Start())
        {
            output(new LaunchOutputLine($"Failed to start '{psi.FileName}'.", true));
            return false;
        }

        lock (_processSync)
        {
            _activeProcess = process;
        }

        using var reg = cancellationToken.Register(() => TryKillProcess(process));

        try
        {
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            return process.ExitCode == 0;
        }
        catch (OperationCanceledException)
        {
            TryKillProcess(process);
            return false;
        }
        finally
        {
            lock (_processSync)
            {
                if (ReferenceEquals(_activeProcess, process))
                {
                    _activeProcess = null;
                }
            }
        }
    }

    private static void TryKillProcess(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch
        {
            // Proces už mohl skončit mezi kontrolou HasExited a Kill.
        }
    }

    private static string? ResolveBuildTarget(string workspaceRoot, LaunchProfile? profile)
    {
        var topSln = Directory.EnumerateFiles(workspaceRoot, "*.sln", SearchOption.TopDirectoryOnly)
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
        if (!string.IsNullOrWhiteSpace(topSln))
        {
            return topSln;
        }

        if (!string.IsNullOrWhiteSpace(profile?.ProjectPath) && File.Exists(profile.ProjectPath))
        {
            return profile.ProjectPath;
        }

        return EnumerateFilesSafe(workspaceRoot, ".sln").FirstOrDefault()
               ?? EnumerateFilesSafe(workspaceRoot, ".csproj").FirstOrDefault();
    }

    private static string ResolveWorkingDirectory(string? preferred, string? projectDir, string workspaceRoot)
    {
        if (!string.IsNullOrWhiteSpace(preferred) && Directory.Exists(preferred))
        {
            return preferred;
        }

        if (!string.IsNullOrWhiteSpace(projectDir) && Directory.Exists(projectDir))
        {
            return projectDir;
        }

        return workspaceRoot;
    }

    private static bool HasEnvVarCaseInsensitive(IDictionary<string, string?> env, string key) =>
        env.Keys.Any(k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase));

    private static IEnumerable<string> EnumerateFilesSafe(string rootPath, string extension)
    {
        var stack = new Stack<string>();
        stack.Push(rootPath);

        while (stack.Count > 0)
        {
            var current = stack.Pop();
            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(current);
            }
            catch
            {
                continue;
            }

            foreach (var file in files)
            {
                if (file.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
                {
                    yield return file;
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

            foreach (var dir in subDirs)
            {
                var name = Path.GetFileName(dir);
                if (!IgnoredDirectories.Contains(name))
                {
                    stack.Push(dir);
                }
            }
        }
    }
}
