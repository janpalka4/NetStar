using System.Text.Json;
using NetStar.Sdk;

namespace NetStar.Plugin.Sql.Caching;

/// <summary>
/// Persists lightweight database catalog snapshots into <see cref="IPluginCache"/>
/// (<c>.ns/cache/netstar.plugin.sql/</c>) so autocompletion and Explorer views stay responsive.
/// </summary>
public sealed class SqlSchemaCache(IPluginCache cache)
{
    private const string Prefix = "schema_";

    public async Task SaveCatalogAsync(string profileId, IReadOnlyList<DbDatabaseNode> catalog, CancellationToken ct = default)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(catalog);
        await cache.WriteAsync($"{Prefix}{SanitizeKey(profileId)}.json", bytes, ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<DbDatabaseNode>> LoadCatalogAsync(string profileId, CancellationToken ct = default)
    {
        var bytes = await cache.ReadAsync($"{Prefix}{SanitizeKey(profileId)}.json", ct).ConfigureAwait(false);
        if (bytes is null || bytes.Length == 0)
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<List<DbDatabaseNode>>(bytes) ?? [];
        }
        catch
        {
            return [];
        }
    }

    private static string SanitizeKey(string profileId) =>
        string.Concat(profileId.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_'));
}
