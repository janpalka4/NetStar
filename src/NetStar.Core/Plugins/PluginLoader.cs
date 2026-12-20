using System.Text.Json;
using NetStar.Sdk;

namespace NetStar.Core.Plugins;

public sealed record PluginManifest(
    string Id,
    string Name,
    string Version,
    string EntryAssembly);

public sealed record PluginLoadProgress(
    string Message,
    int Current,
    int Total,
    string? PluginName = null);

public sealed record LoadedPlugin(
    PluginManifest Manifest,
    IPlugin Instance,
    PluginLoadContext Context);

public sealed class PluginLoader
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public IReadOnlyList<(PluginManifest Manifest, IPlugin Instance, PluginLoadContext Context)> LoadFromDirectory(
        string pluginsRootDirectory)
    {
        var results = LoadFromDirectoryAsync(pluginsRootDirectory).GetAwaiter().GetResult();
        return results.Select(p => (p.Manifest, p.Instance, p.Context)).ToList();
    }

    public Task<IReadOnlyList<LoadedPlugin>> LoadFromDirectoryAsync(
        string pluginsRootDirectory,
        IProgress<PluginLoadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        return Task.Run<IReadOnlyList<LoadedPlugin>>(() =>
        {
            var loaded = new List<LoadedPlugin>();

            if (!Directory.Exists(pluginsRootDirectory))
            {
                progress?.Report(new PluginLoadProgress("No plugins directory found.", 0, 0));
                return loaded;
            }

            var manifestPaths = Directory.EnumerateDirectories(pluginsRootDirectory)
                .Select(dir => Path.Combine(dir, "manifest.json"))
                .Where(File.Exists)
                .ToList();

            if (manifestPaths.Count == 0)
            {
                progress?.Report(new PluginLoadProgress("No plugins to load.", 0, 0));
                return loaded;
            }

            for (var i = 0; i < manifestPaths.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var manifestPath = manifestPaths[i];
                var pluginDir = Path.GetDirectoryName(manifestPath)!;

                PluginManifest? manifest;
                try
                {
                    var json = File.ReadAllText(manifestPath);
                    manifest = JsonSerializer.Deserialize<PluginManifest>(json, JsonOptions);
                }
                catch (Exception ex) when (ex is IOException or JsonException)
                {
                    continue;
                }

                if (manifest is null || string.IsNullOrWhiteSpace(manifest.EntryAssembly))
                {
                    continue;
                }

                progress?.Report(new PluginLoadProgress(
                    $"Loading plugin {manifest.Name}...",
                    i + 1,
                    manifestPaths.Count,
                    manifest.Name));

                var assemblyPath = Path.Combine(pluginDir, manifest.EntryAssembly);
                if (!File.Exists(assemblyPath))
                {
                    continue;
                }

                var context = new PluginLoadContext(assemblyPath);
                var assembly = context.LoadFromAssemblyPath(assemblyPath);
                var pluginType = assembly.GetTypes()
                    .FirstOrDefault(t => typeof(IPlugin).IsAssignableFrom(t) && !t.IsInterface && !t.IsAbstract);

                if (pluginType is null)
                {
                    context.Unload();
                    continue;
                }

                if (Activator.CreateInstance(pluginType) is IPlugin plugin)
                {
                    loaded.Add(new LoadedPlugin(manifest, plugin, context));
                }
                else
                {
                    context.Unload();
                }
            }

            progress?.Report(new PluginLoadProgress(
                $"Loaded {loaded.Count} plugin(s).",
                manifestPaths.Count,
                manifestPaths.Count));

            return loaded;
        }, cancellationToken);
    }
}
