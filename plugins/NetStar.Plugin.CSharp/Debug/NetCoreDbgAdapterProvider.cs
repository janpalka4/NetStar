using System.Diagnostics;
using NetStar.Plugin.CSharp.Debug.Dap;
using NetStar.Sdk;

namespace NetStar.Plugin.CSharp.Debug;

/// <summary>
/// <see cref="IDebugAdapterProvider"/> for C# / .NET projects powered by <c>netcoredbg</c> over DAP.
/// </summary>
public sealed class NetCoreDbgAdapterProvider : IDebugAdapterProvider
{
    public string Id => "netstar.debug.csharp";
    public int Priority => 100;

    public IReadOnlyList<ExceptionFilterOption> ExceptionFilters { get; } =
    [
        new("all", "All Exceptions", DefaultEnabled: false, Description: "Break when any exception is thrown."),
        new("user-unhandled", "User-Unhandled Exceptions", DefaultEnabled: true, Description: "Break when an exception is unhandled in user code.")
    ];

    public bool CanHandle(string workspaceRoot)
    {
        if (string.IsNullOrWhiteSpace(workspaceRoot) || !Directory.Exists(workspaceRoot))
        {
            return false;
        }

        return Directory.EnumerateFiles(workspaceRoot, "*.sln", SearchOption.TopDirectoryOnly).Any() ||
               Directory.EnumerateFiles(workspaceRoot, "*.csproj", SearchOption.AllDirectories).Any();
    }

    public async Task<IDebugSession> StartLaunchAsync(
        string workspaceRoot,
        LaunchProfile profile,
        DebugInitialState initialState,
        CancellationToken cancellationToken = default)
    {
        var programPath = ResolveProgramPath(workspaceRoot, profile);
        var (process, transport, session) = StartAdapterProcess();

        try
        {
            await InitializeAsync(transport, initialState, session, cancellationToken).ConfigureAwait(false);

            var cwd = !string.IsNullOrWhiteSpace(profile.WorkingDirectory)
                ? profile.WorkingDirectory
                : !string.IsNullOrWhiteSpace(profile.ProjectPath)
                    ? Path.GetDirectoryName(profile.ProjectPath) ?? workspaceRoot
                    : workspaceRoot;

            var env = BlazorDebugHelper.BuildLaunchEnvironment(profile, workspaceRoot);

            if (profile.LaunchBrowser)
            {
                session.ConfigureAutoLaunchBrowser(BlazorDebugHelper.ResolveBrowserUrl(profile), profile);
            }

            var launchArgs = new
            {
                name = profile.DisplayName,
                type = "coreclr",
                request = "launch",
                program = programPath,
                args = SplitCommandLineArgs(profile.CommandLineArgs),
                cwd,
                env,
                stopAtEntry = false,
                console = "internalConsole"
            };

            await transport.SendRequestAsync("launch", launchArgs, cancellationToken).ConfigureAwait(false);
            await transport.SendRequestAsync("configurationDone", cancellationToken: cancellationToken)
                .ConfigureAwait(false);

            return session;
        }
        catch
        {
            await session.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public async Task<IDebugSession> StartAttachAsync(
        int processId,
        DebugInitialState initialState,
        CancellationToken cancellationToken = default)
    {
        var (_, transport, session) = StartAdapterProcess();

        try
        {
            await InitializeAsync(transport, initialState, session, cancellationToken).ConfigureAwait(false);

            var attachArgs = new
            {
                type = "coreclr",
                request = "attach",
                processId
            };

            await transport.SendRequestAsync("attach", attachArgs, cancellationToken).ConfigureAwait(false);
            await transport.SendRequestAsync("configurationDone", cancellationToken: cancellationToken)
                .ConfigureAwait(false);

            return session;
        }
        catch
        {
            await session.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public Task<IReadOnlyList<DebugProcessInfo>> ListProcessesAsync(CancellationToken cancellationToken = default) =>
        DotNetProcessLister.ListAsync(cancellationToken);

    private static (Process Process, DapTransport Transport, NetCoreDbgSession Session) StartAdapterProcess()
    {
        var executable = NetCoreDbgLocator.Locate()
            ?? throw new FileNotFoundException(
                $"netcoredbg binary was not found. Bundle it under plugins/NetStar.Plugin.CSharp/netcoredbg/{NetCoreDbgLocator.GetCurrentRid()}/ or add it to PATH.");

        var psi = new ProcessStartInfo
        {
            FileName = executable,
            Arguments = "--interpreter=vscode",
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        var process = Process.Start(psi)
            ?? throw new InvalidOperationException($"Failed to start netcoredbg at '{executable}'.");

        var transport = new DapTransport(process.StandardOutput.BaseStream, process.StandardInput.BaseStream);
        var session = new NetCoreDbgSession(process, transport);
        transport.Start();

        return (process, transport, session);
    }

    private static async Task InitializeAsync(
        DapTransport transport,
        DebugInitialState initialState,
        NetCoreDbgSession session,
        CancellationToken cancellationToken)
    {
        await transport.SendRequestAsync("initialize", new DapInitializeRequestArgs(), cancellationToken)
            .ConfigureAwait(false);

        foreach (var group in initialState.Breakpoints.GroupBy(b => b.FilePath, StringComparer.OrdinalIgnoreCase))
        {
            await session.SetBreakpointsAsync(group.Key, group.ToList(), cancellationToken).ConfigureAwait(false);
        }

        if (initialState.FunctionBreakpoints.Count > 0)
        {
            await session.SetFunctionBreakpointsAsync(initialState.FunctionBreakpoints, cancellationToken)
                .ConfigureAwait(false);
        }

        await session.SetExceptionFiltersAsync(initialState.EnabledExceptionFilters, cancellationToken)
            .ConfigureAwait(false);
    }

    private static string ResolveProgramPath(string workspaceRoot, LaunchProfile profile)
    {
        if (!string.IsNullOrWhiteSpace(profile.ExecutablePath))
        {
            return profile.ExecutablePath;
        }

        if (!string.IsNullOrWhiteSpace(profile.ProjectPath))
        {
            var projectDir = Path.GetDirectoryName(profile.ProjectPath) ?? workspaceRoot;
            var assemblyName = Path.GetFileNameWithoutExtension(profile.ProjectPath);
            var debugDir = Path.Combine(projectDir, "bin", "Debug");
            if (Directory.Exists(debugDir))
            {
                var dll = BlazorDebugHelper.SelectServerAssembly(
                    Directory.EnumerateFiles(debugDir, $"{assemblyName}.dll", SearchOption.AllDirectories),
                    assemblyName);
                if (dll is not null)
                {
                    return dll;
                }
            }
        }

        throw new FileNotFoundException(
            $"Could not resolve compiled output assembly for launch profile '{profile.DisplayName}'. Ensure the project is built in Debug configuration.");
    }

    private static List<string> SplitCommandLineArgs(string? args)
    {
        if (string.IsNullOrWhiteSpace(args))
        {
            return [];
        }

        var result = new List<string>();
        var current = new System.Text.StringBuilder();
        var inQuotes = false;

        foreach (var ch in args)
        {
            if (ch == '"')
            {
                inQuotes = !inQuotes;
            }
            else if (char.IsWhiteSpace(ch) && !inQuotes)
            {
                if (current.Length > 0)
                {
                    result.Add(current.ToString());
                    current.Clear();
                }
            }
            else
            {
                current.Append(ch);
            }
        }

        if (current.Length > 0)
        {
            result.Add(current.ToString());
        }

        return result;
    }
}
