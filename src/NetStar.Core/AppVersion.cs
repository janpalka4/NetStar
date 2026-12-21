using System.Reflection;

namespace NetStar.Core;

/// <summary>
/// Resolves the current IDE display version from <see cref="AssemblyInformationalVersionAttribute"/>
/// populated by <c>Directory.Build.props</c> and CI nightly build parameters.
/// </summary>
public static class AppVersion
{
    public static string Current { get; } = Resolve();

    private static string Resolve()
    {
        var assembly = Assembly.GetEntryAssembly() ?? typeof(AppVersion).Assembly;
        var info = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(info))
        {
            return info;
        }

        return assembly.GetName().Version?.ToString(3) ?? "0.1.0";
    }
}
