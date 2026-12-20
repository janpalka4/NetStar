using System.Diagnostics;
using System.Text;
using NetStar.Sdk;

namespace NetStar.Plugin.CSharp;

/// <summary>
/// Discovers installed .NET project/solution templates via <c>dotnet new</c>,
/// retrieves all template options from <c>--help</c>, and creates projects/solutions.
/// </summary>
public sealed class DotNetProjectTemplateProvider : IProjectTemplateProvider
{
    public const string ProviderId = "netstar.plugin.csharp.templates";

    private readonly object _cacheGate = new();
    private IReadOnlyList<ProjectTemplateInfo>? _cachedTemplates;
    private readonly Dictionary<string, ProjectTemplateDetails> _detailsCache = new(StringComparer.OrdinalIgnoreCase);

    public string Id => ProviderId;
    public string DisplayName => ".NET / C# Templates";
    public int Priority => 100;

    public async Task<IReadOnlyList<ProjectTemplateInfo>> ListTemplatesAsync(
        CancellationToken cancellationToken = default)
    {
        lock (_cacheGate)
        {
            if (_cachedTemplates is not null)
            {
                return _cachedTemplates;
            }
        }

        var (exitCode, stdout, stderr) = await RunDotNetAsync(
            ["new", "list", "--columns-all"],
            workingDirectory: null,
            cancellationToken).ConfigureAwait(false);

        if (exitCode != 0 && string.IsNullOrWhiteSpace(stdout))
        {
            throw new InvalidOperationException(
                string.IsNullOrWhiteSpace(stderr)
                    ? $"dotnet new list failed with exit code {exitCode}."
                    : stderr.Trim());
        }

        var templates = DotNetTemplateOutputParser.ParseTemplateList(stdout, ProviderId);
        lock (_cacheGate)
        {
            _cachedTemplates = templates;
        }

        return templates;
    }

    public async Task<ProjectTemplateDetails?> GetTemplateDetailsAsync(
        string shortName,
        string? language = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(shortName))
        {
            return null;
        }

        var cacheKey = $"{shortName}|{language ?? string.Empty}";
        lock (_cacheGate)
        {
            if (_detailsCache.TryGetValue(cacheKey, out var cached))
            {
                return cached;
            }
        }

        var templates = await ListTemplatesAsync(cancellationToken).ConfigureAwait(false);
        var baseTemplate = templates.FirstOrDefault(t =>
            string.Equals(t.ShortName, shortName, StringComparison.OrdinalIgnoreCase))
            ?? new ProjectTemplateInfo
            {
                ProviderId = ProviderId,
                ShortName = shortName,
                DisplayName = shortName,
                Language = language,
                Type = "project"
            };

        var args = new List<string> { "new", shortName, "--help" };
        if (!string.IsNullOrWhiteSpace(language) && baseTemplate.AvailableLanguages.Count > 0)
        {
            args.Add("--language");
            args.Add(language);
        }

        var (exitCode, stdout, _) = await RunDotNetAsync(args, workingDirectory: null, cancellationToken)
            .ConfigureAwait(false);

        if (exitCode != 0 && string.IsNullOrWhiteSpace(stdout))
        {
            return new ProjectTemplateDetails(baseTemplate, []);
        }

        var details = DotNetTemplateOutputParser.ParseTemplateHelp(stdout, baseTemplate);
        lock (_cacheGate)
        {
            _detailsCache[cacheKey] = details;
        }

        return details;
    }

    public async Task<ProjectCreationResult> CreateAsync(
        ProjectCreationRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var outputLog = new StringBuilder();
        try
        {
            var details = await GetTemplateDetailsAsync(
                request.TemplateShortName,
                request.Language,
                cancellationToken).ConfigureAwait(false);

            var isSolutionTemplate = details?.Template.IsSolution == true;
            var createWrappingSolution = request.CreateSolution && !isSolutionTemplate;

            var solutionDir = request.OutputDirectory;
            var projectDir = createWrappingSolution
                ? Path.Combine(solutionDir, request.Name)
                : request.OutputDirectory;

            Directory.CreateDirectory(projectDir);

            var projectRequest = createWrappingSolution
                ? request with { OutputDirectory = projectDir }
                : request;

            var createArgs = DotNetTemplateOutputParser.BuildCreateArguments(
                projectRequest,
                details?.Options);

            var (exitCode, stdout, stderr) = await RunDotNetAsync(
                createArgs,
                projectDir,
                cancellationToken).ConfigureAwait(false);

            AppendOutput(outputLog, stdout, stderr);
            if (exitCode != 0)
            {
                return new ProjectCreationResult(
                    false,
                    null,
                    outputLog.ToString(),
                    FirstNonEmptyLine(stderr) ?? $"dotnet new failed with exit code {exitCode}.");
            }

            if (createWrappingSolution)
            {
                // Multi-project templates (such as Blazor Web App with Client) already generate
                // their own solution file inside projectDir. In that case, don't create a second
                // empty solution file in solutionDir.
                var existingSolution = Directory.EnumerateFiles(projectDir, "*.slnx", SearchOption.TopDirectoryOnly)
                    .Concat(Directory.EnumerateFiles(projectDir, "*.sln", SearchOption.TopDirectoryOnly))
                    .FirstOrDefault();
                if (existingSolution is not null)
                {
                    return new ProjectCreationResult(true, projectDir, outputLog.ToString());
                }

                var slnName = string.IsNullOrWhiteSpace(request.SolutionName)
                    ? request.Name
                    : request.SolutionName.Trim();

                var (slnExit, slnOut, slnErr) = await RunDotNetAsync(
                    ["new", "sln", "-n", slnName, "-o", solutionDir],
                    solutionDir,
                    cancellationToken).ConfigureAwait(false);

                AppendOutput(outputLog, slnOut, slnErr);
                if (slnExit != 0)
                {
                    return new ProjectCreationResult(
                        false,
                        projectDir,
                        outputLog.ToString(),
                        FirstNonEmptyLine(slnErr) ?? $"Failed to create solution file (exit code {slnExit}).");
                }

                var projectFiles = Directory.EnumerateFiles(projectDir, "*.*proj", SearchOption.AllDirectories)
                    .ToList();

                if (projectFiles.Count > 0)
                {
                    var slnFile = Directory.EnumerateFiles(solutionDir, "*.slnx", SearchOption.TopDirectoryOnly)
                        .Concat(Directory.EnumerateFiles(solutionDir, "*.sln", SearchOption.TopDirectoryOnly))
                        .FirstOrDefault();

                    foreach (var projectFile in projectFiles)
                    {
                        var addArgs = slnFile is not null
                            ? new List<string> { "sln", slnFile, "add", projectFile }
                            : new List<string> { "sln", "add", projectFile };

                        var (addExit, addOut, addErr) = await RunDotNetAsync(
                            addArgs,
                            solutionDir,
                            cancellationToken).ConfigureAwait(false);

                        AppendOutput(outputLog, addOut, addErr);
                        if (addExit != 0)
                        {
                            return new ProjectCreationResult(
                                false,
                                solutionDir,
                                outputLog.ToString(),
                                FirstNonEmptyLine(addErr) ?? $"Failed to add project to solution (exit code {addExit}).");
                        }
                    }
                }

                return new ProjectCreationResult(true, solutionDir, outputLog.ToString());
            }

            return new ProjectCreationResult(true, projectDir, outputLog.ToString());
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new ProjectCreationResult(false, null, outputLog.ToString(), ex.Message);
        }
    }

    private static async Task<(int ExitCode, string StdOut, string StdErr)> RunDotNetAsync(
        IReadOnlyList<string> arguments,
        string? workingDirectory,
        CancellationToken cancellationToken)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "dotnet",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        if (!string.IsNullOrWhiteSpace(workingDirectory))
        {
            psi.WorkingDirectory = workingDirectory;
        }

        foreach (var arg in arguments)
        {
            psi.ArgumentList.Add(arg);
        }

        using var process = new Process { StartInfo = psi };
        process.Start();

        var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);

        try
        {
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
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
                // Ignore kill errors during cancellation.
            }

            throw;
        }

        var stdout = await stdoutTask.ConfigureAwait(false);
        var stderr = await stderrTask.ConfigureAwait(false);
        return (process.ExitCode, stdout, stderr);
    }

    private static void AppendOutput(StringBuilder log, string stdout, string stderr)
    {
        if (!string.IsNullOrWhiteSpace(stdout))
        {
            log.AppendLine(stdout.TrimEnd());
        }

        if (!string.IsNullOrWhiteSpace(stderr))
        {
            log.AppendLine(stderr.TrimEnd());
        }
    }

    private static string? FirstNonEmptyLine(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        return text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .FirstOrDefault();
    }
}
