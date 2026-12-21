using System.Text.Json;
using System.Text.RegularExpressions;
using NetStar.Sdk;

namespace NetStar.Core.Sql;

/// <summary>
/// Manages registered <see cref="IDatabaseProvider"/> implementations, workspace connection profiles
/// (persisted in <c>.ns/sql-connections.json</c> without plaintext passwords), active connections,
/// and lightweight schema caching for autocompletion and Explorer views.
/// </summary>
public sealed partial class DatabaseConnectionService : IDatabaseCatalogProvider, IAsyncDisposable
{
    private const string ConnectionsFileName = "sql-connections.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly object _sync = new();
    private readonly Dictionary<SqlDialectId, IDatabaseProvider> _providers = [];
    private readonly List<DatabaseConnectionProfile> _profiles = [];
    private readonly Dictionary<string, IDatabaseConnection> _openConnections = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, IReadOnlyList<DbDatabaseNode>> _cachedCatalogs = new(StringComparer.OrdinalIgnoreCase);

    public ISecretStore SecretStore { get; }

    private string? _workspaceRoot;
    private string? _activeProfileId;

    public DatabaseConnectionService(ISecretStore? secretStore = null)
    {
        SecretStore = secretStore ?? new OsSecretStore();
    }

    public event EventHandler? ProvidersChanged;
    public event EventHandler? ProfilesChanged;
    public event EventHandler<IDatabaseConnection?>? ActiveConnectionChanged;
    public event EventHandler? CatalogChanged;

    public IReadOnlyList<IDatabaseProvider> Providers
    {
        get { lock (_sync) return _providers.Values.OrderBy(p => p.DisplayName, StringComparer.OrdinalIgnoreCase).ToList(); }
    }

    public IReadOnlyList<DatabaseConnectionProfile> Profiles
    {
        get { lock (_sync) return _profiles.ToList(); }
    }

    public IDatabaseConnection? ActiveConnection
    {
        get
        {
            lock (_sync)
            {
                return _activeProfileId is not null && _openConnections.TryGetValue(_activeProfileId, out var conn)
                    ? conn
                    : null;
            }
        }
    }

    public IReadOnlyList<DbDatabaseNode> GetCachedCatalog(string profileId)
    {
        lock (_sync)
        {
            return _cachedCatalogs.TryGetValue(profileId, out var cat) ? cat : [];
        }
    }

    public IReadOnlyList<DbDatabaseNode> GetActiveCatalog()
    {
        lock (_sync)
        {
            return _activeProfileId is not null && _cachedCatalogs.TryGetValue(_activeProfileId, out var cat)
                ? cat
                : [];
        }
    }

    public void Register(IDatabaseProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        lock (_sync)
        {
            _providers[provider.Dialect] = provider;
        }

        ProvidersChanged?.Invoke(this, EventArgs.Empty);
    }

    public IDatabaseProvider? GetProvider(SqlDialectId dialect)
    {
        lock (_sync)
        {
            return _providers.GetValueOrDefault(dialect);
        }
    }

    public void SetWorkspaceRoot(string? workspaceRoot)
    {
        lock (_sync)
        {
            _workspaceRoot = workspaceRoot;
            _profiles.Clear();

            if (!string.IsNullOrWhiteSpace(workspaceRoot))
            {
                var path = GetStoragePath(workspaceRoot);
                if (File.Exists(path))
                {
                    try
                    {
                        var json = File.ReadAllText(path);
                        var loaded = JsonSerializer.Deserialize<List<DatabaseConnectionProfile>>(json, JsonOptions);
                        if (loaded is not null)
                        {
                            _profiles.AddRange(loaded);
                        }
                    }
                    catch
                    {
                        // Ignore malformed user config and start empty.
                    }
                }
            }
        }

        ProfilesChanged?.Invoke(this, EventArgs.Empty);
    }

    public void AddOrUpdateProfile(DatabaseConnectionProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        lock (_sync)
        {
            var idx = _profiles.FindIndex(p => string.Equals(p.Id, profile.Id, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0)
            {
                _profiles[idx] = profile;
            }
            else
            {
                _profiles.Add(profile);
            }

            PersistLocked();
        }

        ProfilesChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task RemoveProfileAsync(string profileId)
    {
        await DisconnectAsync(profileId).ConfigureAwait(false);
        lock (_sync)
        {
            _profiles.RemoveAll(p => string.Equals(p.Id, profileId, StringComparison.OrdinalIgnoreCase));
            _cachedCatalogs.Remove(profileId);
            PersistLocked();
        }

        ProfilesChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task<ConnectionTestResult> TestConnectionAsync(
        DatabaseConnectionProfile profile,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var provider = GetProvider(profile.Dialect);
        if (provider is null)
        {
            return new ConnectionTestResult(false, $"No provider registered for dialect '{profile.Dialect}'.", TimeSpan.Zero);
        }

        return await provider.TestConnectionAsync(profile, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IDatabaseConnection> ConnectAsync(
        DatabaseConnectionProfile profile,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var provider = GetProvider(profile.Dialect)
            ?? throw new InvalidOperationException($"No database provider registered for dialect '{profile.Dialect}'.");

        var resolvedProfile = ExpandEnvironmentPlaceholders(profile);
        var connection = await provider.OpenAsync(resolvedProfile, cancellationToken).ConfigureAwait(false);

        IDatabaseConnection? previous = null;
        lock (_sync)
        {
            if (_openConnections.TryGetValue(profile.Id, out previous))
            {
                _openConnections.Remove(profile.Id);
            }

            _openConnections[profile.Id] = connection;
            _activeProfileId = profile.Id;
        }

        if (previous is not null)
        {
            await previous.DisposeAsync().ConfigureAwait(false);
        }

        ActiveConnectionChanged?.Invoke(this, connection);
        CatalogChanged?.Invoke(this, EventArgs.Empty);
        return connection;
    }

    public async Task<IReadOnlyList<DbDatabaseNode>> RefreshCatalogAsync(
        string profileId,
        CancellationToken cancellationToken = default)
    {
        IDatabaseConnection? conn;
        lock (_sync)
        {
            _openConnections.TryGetValue(profileId, out conn);
        }

        if (conn is null)
        {
            return [];
        }

        var catalog = await conn.GetCatalogAsync(cancellationToken).ConfigureAwait(false);
        lock (_sync)
        {
            _cachedCatalogs[profileId] = catalog;
        }

        CatalogChanged?.Invoke(this, EventArgs.Empty);
        return catalog;
    }

    public IDatabaseConnection? GetOpenConnection(string profileId)
    {
        lock (_sync)
        {
            return _openConnections.GetValueOrDefault(profileId);
        }
    }

    public void SetActiveProfile(string? profileId)
    {
        IDatabaseConnection? active;
        lock (_sync)
        {
            _activeProfileId = profileId;
            active = profileId is not null && _openConnections.TryGetValue(profileId, out var c) ? c : null;
        }

        ActiveConnectionChanged?.Invoke(this, active);
        CatalogChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task DisconnectAsync(string profileId)
    {
        IDatabaseConnection? conn;
        bool wasActive;
        lock (_sync)
        {
            _openConnections.Remove(profileId, out conn);
            wasActive = string.Equals(_activeProfileId, profileId, StringComparison.OrdinalIgnoreCase);
            if (wasActive)
            {
                _activeProfileId = _openConnections.Keys.FirstOrDefault();
            }
        }

        if (conn is not null)
        {
            await conn.DisposeAsync().ConfigureAwait(false);
        }

        if (wasActive)
        {
            ActiveConnectionChanged?.Invoke(this, ActiveConnection);
            CatalogChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public static bool NeedsPasswordPrompt(DatabaseConnectionProfile profile)
    {
        if (profile.Mode != DatabaseConnectionMode.Remote || profile.Dialect == SqlDialectId.Sqlite)
        {
            return false;
        }

        var cs = profile.ConnectionString;
        if (string.IsNullOrWhiteSpace(cs))
        {
            return false;
        }

        // Integrated security / trusted connection does not use a password.
        if (cs.Contains("Integrated Security=true", StringComparison.OrdinalIgnoreCase) ||
            cs.Contains("Integrated Security=SSPI", StringComparison.OrdinalIgnoreCase) ||
            cs.Contains("Trusted_Connection=true", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var match = SecretFieldRegex().Match(cs);
        if (!match.Success)
        {
            return false;
        }

        var value = match.Groups["val"].Value.Trim();
        return string.IsNullOrEmpty(value);
    }

    public static string InjectPassword(string connectionString, string password)
    {
        if (SecretFieldRegex().IsMatch(connectionString))
        {
            return SecretFieldRegex().Replace(connectionString, m => $"{m.Groups["key"].Value}={password}");
        }

        var sep = connectionString.EndsWith(';') ? string.Empty : ";";
        return $"{connectionString}{sep}Password={password}";
    }

    public static string StripSensitiveCredentials(string? connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return string.Empty;
        }

        return SecretFieldRegex().Replace(connectionString, match =>
        {
            var value = match.Groups["val"].Value.Trim();
            // Keep explicit ${ENV:...} references because they contain no plaintext secret.
            if (value.StartsWith("${ENV:", StringComparison.OrdinalIgnoreCase) && value.EndsWith('}'))
            {
                return match.Value;
            }

            return $"{match.Groups["key"].Value}=";
        });
    }

    private static DatabaseConnectionProfile ExpandEnvironmentPlaceholders(DatabaseConnectionProfile profile)
    {
        if (string.IsNullOrWhiteSpace(profile.ConnectionString))
        {
            return profile;
        }

        var expanded = EnvVarRegex().Replace(profile.ConnectionString, m =>
            Environment.GetEnvironmentVariable(m.Groups["name"].Value) ?? string.Empty);

        return profile with { ConnectionString = expanded };
    }

    private void PersistLocked()
    {
        if (string.IsNullOrWhiteSpace(_workspaceRoot))
        {
            return;
        }

        try
        {
            var path = GetStoragePath(_workspaceRoot);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var sanitized = _profiles.Select(p => p with
            {
                ConnectionString = StripSensitiveCredentials(p.ConnectionString)
            }).ToList();
            File.WriteAllText(path, JsonSerializer.Serialize(sanitized, JsonOptions));
        }
        catch
        {
            // Ignore IO errors when saving workspace metadata.
        }
    }

    private static string GetStoragePath(string workspaceRoot) =>
        Path.Combine(workspaceRoot, ".ns", ConnectionsFileName);

    public async ValueTask DisposeAsync()
    {
        List<IDatabaseConnection> toDispose;
        lock (_sync)
        {
            toDispose = _openConnections.Values.ToList();
            _openConnections.Clear();
            _activeProfileId = null;
        }

        foreach (var conn in toDispose)
        {
            await conn.DisposeAsync().ConfigureAwait(false);
        }
    }

    [GeneratedRegex(@"(?<key>(?:Password|Pwd))\s*=\s*(?<val>[^;]*)", RegexOptions.IgnoreCase)]
    private static partial Regex SecretFieldRegex();

    [GeneratedRegex(@"\$\{ENV:(?<name>[A-Za-z_][A-Za-z0-9_]*)\}", RegexOptions.IgnoreCase)]
    private static partial Regex EnvVarRegex();
}
