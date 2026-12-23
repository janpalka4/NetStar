using System.Text.Json;
using System.Text.Json.Nodes;
using NetStar.Sdk;

namespace NetStar.Core.Launch;

/// <summary>
/// Služba jádra spravující registrované <see cref="ILaunchProvider"/>, aktivní launch profil
/// a životní cyklus buildu a běhu aplikace.
/// </summary>
public sealed class LaunchService : ILaunchMonitor
{
    private const string WorkspaceSettingsFileName = "workspace.json";
    private const string SelectedProfileKey = "selectedLaunchProfile";

    private readonly Dictionary<string, ILaunchProvider> _providers = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<LaunchProfile> _profiles = [];
    private readonly object _sync = new();

    private string? _workspaceRoot;
    private ILaunchProvider? _activeProvider;
    private LaunchProfile? _selectedProfile;
    private LaunchState _state = LaunchState.Idle;
    private CancellationTokenSource? _activeCts;

    public IReadOnlyCollection<ILaunchProvider> Providers => _providers.Values;
    public IReadOnlyList<LaunchProfile> Profiles
    {
        get
        {
            lock (_sync)
            {
                return _profiles.ToList();
            }
        }
    }

    public LaunchProfile? SelectedProfile
    {
        get
        {
            lock (_sync)
            {
                return _selectedProfile;
            }
        }
    }

    public LaunchState State
    {
        get
        {
            lock (_sync)
            {
                return _state;
            }
        }
    }

    public bool IsAvailable
    {
        get
        {
            lock (_sync)
            {
                return _activeProvider is not null && !string.IsNullOrWhiteSpace(_workspaceRoot);
            }
        }
    }

    public bool CanBuild => IsAvailable && State == LaunchState.Idle;
    public bool CanRun => IsAvailable && SelectedProfile is not null && State == LaunchState.Idle;
    public bool CanStop => State is LaunchState.Building or LaunchState.Running;

    public event EventHandler? ProfilesChanged;
    public event EventHandler<LaunchState>? StateChanged;
    public event EventHandler<LaunchOutputLine>? OutputReceived;

    public void Register(ILaunchProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        lock (_sync)
        {
            _providers[provider.Id] = provider;
        }
    }

    public bool Unregister(string providerId)
    {
        lock (_sync)
        {
            return _providers.Remove(providerId);
        }
    }

    public ILaunchProvider? ResolveProvider(string workspaceRoot)
    {
        if (string.IsNullOrWhiteSpace(workspaceRoot))
        {
            return null;
        }

        lock (_sync)
        {
            return _providers.Values
                .Where(p => p.CanHandle(workspaceRoot))
                .OrderByDescending(p => p.Priority)
                .ThenBy(p => p.Id, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault();
        }
    }

    public async Task RefreshAsync(string? workspaceRoot, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(workspaceRoot))
        {
            lock (_sync)
            {
                _workspaceRoot = null;
                _activeProvider = null;
                _profiles.Clear();
                _selectedProfile = null;
            }

            ProfilesChanged?.Invoke(this, EventArgs.Empty);
            return;
        }

        var provider = ResolveProvider(workspaceRoot);
        IReadOnlyList<LaunchProfile> discovered = [];
        if (provider is not null)
        {
            try
            {
                discovered = await provider.DiscoverProfilesAsync(workspaceRoot, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                OutputReceived?.Invoke(this, new LaunchOutputLine($"Failed to discover launch profiles: {ex.Message}", true));
            }
        }

        var savedProfileId = ReadSavedProfileId(workspaceRoot);

        lock (_sync)
        {
            var previousSelectedId = _selectedProfile?.Id;
            _workspaceRoot = workspaceRoot;
            _activeProvider = provider;
            _profiles.Clear();
            _profiles.AddRange(discovered);

            _selectedProfile =
                _profiles.FirstOrDefault(p => string.Equals(p.Id, previousSelectedId, StringComparison.OrdinalIgnoreCase))
                ?? _profiles.FirstOrDefault(p => string.Equals(p.Id, savedProfileId, StringComparison.OrdinalIgnoreCase))
                ?? _profiles.FirstOrDefault();
        }

        ProfilesChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SelectProfile(string profileId)
    {
        string? root;
        LaunchProfile? selected;
        lock (_sync)
        {
            selected = _profiles.FirstOrDefault(p => string.Equals(p.Id, profileId, StringComparison.OrdinalIgnoreCase));
            if (selected is null)
            {
                return;
            }

            _selectedProfile = selected;
            root = _workspaceRoot;
        }

        if (!string.IsNullOrWhiteSpace(root))
        {
            SaveProfileId(root, selected.Id);
        }

        ProfilesChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task<bool> BuildAsync(CancellationToken cancellationToken = default)
    {
        ILaunchProvider? provider;
        string? root;
        LaunchProfile? profile;
        CancellationTokenSource cts;

        lock (_sync)
        {
            if (_state != LaunchState.Idle || _activeProvider is null || string.IsNullOrWhiteSpace(_workspaceRoot))
            {
                return false;
            }

            provider = _activeProvider;
            root = _workspaceRoot;
            profile = _selectedProfile;
            cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            _activeCts = cts;
        }

        SetState(LaunchState.Building);
        try
        {
            return await provider.BuildAsync(root, profile, EmitOutput, cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception ex)
        {
            EmitOutput(new LaunchOutputLine($"Build error: {ex.Message}", true));
            return false;
        }
        finally
        {
            ReleaseCts(cts);
            SetState(LaunchState.Idle);
        }
    }

    public async Task<bool> BuildAndRunAsync(CancellationToken cancellationToken = default)
    {
        ILaunchProvider? provider;
        string? root;
        LaunchProfile? profile;
        CancellationTokenSource cts;

        lock (_sync)
        {
            if (_state != LaunchState.Idle || _activeProvider is null || string.IsNullOrWhiteSpace(_workspaceRoot) || _selectedProfile is null)
            {
                return false;
            }

            provider = _activeProvider;
            root = _workspaceRoot;
            profile = _selectedProfile;
            cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            _activeCts = cts;
        }

        SetState(LaunchState.Building);
        try
        {
            var buildOk = await provider.BuildAsync(root, profile, EmitOutput, cts.Token).ConfigureAwait(false);
            if (!buildOk || cts.IsCancellationRequested)
            {
                return false;
            }

            SetState(LaunchState.Running);
            return await provider.RunAsync(root, profile, EmitOutput, cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception ex)
        {
            EmitOutput(new LaunchOutputLine($"Run error: {ex.Message}", true));
            return false;
        }
        finally
        {
            ReleaseCts(cts);
            SetState(LaunchState.Idle);
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        ILaunchProvider? provider;
        CancellationTokenSource? cts;

        lock (_sync)
        {
            provider = _activeProvider;
            cts = _activeCts;
        }

        if (cts is not null)
        {
            try
            {
                await cts.CancelAsync().ConfigureAwait(false);
            }
            catch (ObjectDisposedException)
            {
            }
        }

        if (provider is not null)
        {
            try
            {
                await provider.StopAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                EmitOutput(new LaunchOutputLine($"Stop error: {ex.Message}", true));
            }
        }
    }

    private void EmitOutput(LaunchOutputLine line) => OutputReceived?.Invoke(this, line);

    private void SetState(LaunchState newState)
    {
        bool changed;
        lock (_sync)
        {
            changed = _state != newState;
            _state = newState;
        }

        if (changed)
        {
            StateChanged?.Invoke(this, newState);
        }
    }

    private void ReleaseCts(CancellationTokenSource cts)
    {
        lock (_sync)
        {
            if (ReferenceEquals(_activeCts, cts))
            {
                _activeCts = null;
            }
        }

        cts.Dispose();
    }

    private static string GetWorkspaceSettingsPath(string workspaceRoot) =>
        Path.Combine(workspaceRoot, ".ns", WorkspaceSettingsFileName);

    private static string? ReadSavedProfileId(string workspaceRoot)
    {
        try
        {
            var path = GetWorkspaceSettingsPath(workspaceRoot);
            if (!File.Exists(path))
            {
                return null;
            }

            var text = File.ReadAllText(path);
            var node = JsonNode.Parse(text, documentOptions: new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true
            });
            return node?[SelectedProfileKey]?.GetValue<string>();
        }
        catch
        {
            return null;
        }
    }

    private static void SaveProfileId(string workspaceRoot, string profileId)
    {
        try
        {
            var path = GetWorkspaceSettingsPath(workspaceRoot);
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            JsonObject root;
            if (File.Exists(path))
            {
                var existing = File.ReadAllText(path);
                root = JsonNode.Parse(existing, documentOptions: new JsonDocumentOptions
                {
                    CommentHandling = JsonCommentHandling.Skip,
                    AllowTrailingCommas = true
                }) as JsonObject ?? new JsonObject();
            }
            else
            {
                root = new JsonObject();
            }

            root[SelectedProfileKey] = profileId;
            var json = root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(path, json);
        }
        catch
        {
            // Perzistence posledního profilu nesmí shodit IDE.
        }
    }
}
