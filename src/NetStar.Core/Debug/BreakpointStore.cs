using System.Text.Json;
using System.Text.Json.Nodes;
using NetStar.Sdk;

namespace NetStar.Core.Debug;

/// <summary>
/// Manages source-line breakpoints, function breakpoints, exception filters, and runtime verification
/// statuses with optional persistence in <c>&lt;workspaceRoot&gt;/.ns/debug.json</c>.
/// </summary>
public sealed class BreakpointStore
{
    private const string DebugSettingsFileName = "debug.json";
    private const string BreakpointsKey = "breakpoints";
    private const string FunctionBreakpointsKey = "functionBreakpoints";
    private const string ExceptionFiltersKey = "exceptionFilters";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly object _sync = new();
    private readonly List<BreakpointSpec> _breakpoints = [];
    private readonly List<FunctionBreakpointSpec> _functionBreakpoints = [];
    private readonly HashSet<string> _enabledExceptionFilters = new(StringComparer.OrdinalIgnoreCase) { "user-unhandled" };
    private readonly Dictionary<string, BreakpointStatus> _statuses = new(StringComparer.OrdinalIgnoreCase);

    private string? _workspaceRoot;

    public event EventHandler<string>? FileBreakpointsChanged;
    public event EventHandler? FunctionBreakpointsChanged;
    public event EventHandler? ExceptionFiltersChanged;
    public event EventHandler? StatusesChanged;

    public IReadOnlyList<BreakpointSpec> AllBreakpoints
    {
        get
        {
            lock (_sync)
            {
                return _breakpoints.ToList();
            }
        }
    }

    public IReadOnlyList<FunctionBreakpointSpec> AllFunctionBreakpoints
    {
        get
        {
            lock (_sync)
            {
                return _functionBreakpoints.ToList();
            }
        }
    }

    public IReadOnlyCollection<string> EnabledExceptionFilters
    {
        get
        {
            lock (_sync)
            {
                return _enabledExceptionFilters.ToList();
            }
        }
    }

    public IReadOnlyList<BreakpointSpec> GetForFile(string filePath)
    {
        var normalized = NormalizePath(filePath);
        lock (_sync)
        {
            return _breakpoints
                .Where(b => string.Equals(b.FilePath, normalized, PathComparison))
                .OrderBy(b => b.Line)
                .ToList();
        }
    }

    public BreakpointStatus? GetStatus(string breakpointId)
    {
        lock (_sync)
        {
            return _statuses.TryGetValue(breakpointId, out var status) ? status : null;
        }
    }

    public DebugInitialState CreateInitialState()
    {
        lock (_sync)
        {
            return new DebugInitialState(
                _breakpoints.ToList(),
                _functionBreakpoints.ToList(),
                _enabledExceptionFilters.ToList());
        }
    }

    public BreakpointSpec? ToggleBreakpoint(string filePath, int line)
    {
        if (string.IsNullOrWhiteSpace(filePath) || line < 1)
        {
            return null;
        }

        var normalized = NormalizePath(filePath);
        BreakpointSpec? added = null;
        lock (_sync)
        {
            var existingIndex = _breakpoints.FindIndex(b =>
                string.Equals(b.FilePath, normalized, PathComparison) && b.Line == line);

            if (existingIndex >= 0)
            {
                var removed = _breakpoints[existingIndex];
                _breakpoints.RemoveAt(existingIndex);
                _statuses.Remove(removed.Id);
            }
            else
            {
                added = new BreakpointSpec
                {
                    FilePath = normalized,
                    Line = line,
                    Enabled = true
                };
                _breakpoints.Add(added);
            }
        }

        Persist();
        FileBreakpointsChanged?.Invoke(this, normalized);
        return added;
    }

    public BreakpointSpec AddOrUpdateBreakpoint(BreakpointSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var normalized = spec with { FilePath = NormalizePath(spec.FilePath) };

        lock (_sync)
        {
            var existingIndex = _breakpoints.FindIndex(b =>
                string.Equals(b.Id, normalized.Id, StringComparison.OrdinalIgnoreCase));

            if (existingIndex >= 0)
            {
                _breakpoints[existingIndex] = normalized;
            }
            else
            {
                _breakpoints.Add(normalized);
            }
        }

        Persist();
        FileBreakpointsChanged?.Invoke(this, normalized.FilePath);
        return normalized;
    }

    public bool SetEnabled(string filePath, int line, bool enabled)
    {
        var normalized = NormalizePath(filePath);
        lock (_sync)
        {
            var idx = _breakpoints.FindIndex(b =>
                string.Equals(b.FilePath, normalized, PathComparison) && b.Line == line);
            if (idx < 0)
            {
                return false;
            }

            _breakpoints[idx] = _breakpoints[idx] with { Enabled = enabled };
        }

        Persist();
        FileBreakpointsChanged?.Invoke(this, normalized);
        return true;
    }

    public bool ToggleEnabledAt(string filePath, int line)
    {
        var normalized = NormalizePath(filePath);
        bool found;
        lock (_sync)
        {
            var idx = _breakpoints.FindIndex(b =>
                string.Equals(b.FilePath, normalized, PathComparison) && b.Line == line);
            if (idx < 0)
            {
                return false;
            }

            _breakpoints[idx] = _breakpoints[idx] with { Enabled = !_breakpoints[idx].Enabled };
            found = true;
        }

        if (found)
        {
            Persist();
            FileBreakpointsChanged?.Invoke(this, normalized);
        }

        return found;
    }

    public bool RemoveBreakpoint(string breakpointId)
    {
        string? affectedFile = null;
        lock (_sync)
        {
            var idx = _breakpoints.FindIndex(b =>
                string.Equals(b.Id, breakpointId, StringComparison.OrdinalIgnoreCase));
            if (idx < 0)
            {
                return false;
            }

            affectedFile = _breakpoints[idx].FilePath;
            _breakpoints.RemoveAt(idx);
            _statuses.Remove(breakpointId);
        }

        Persist();
        if (affectedFile is not null)
        {
            FileBreakpointsChanged?.Invoke(this, affectedFile);
        }

        return true;
    }

    public void ClearAllBreakpoints()
    {
        List<string> affectedFiles;
        bool hadFunctions;
        lock (_sync)
        {
            affectedFiles = _breakpoints.Select(b => b.FilePath).Distinct(PathComparer).ToList();
            hadFunctions = _functionBreakpoints.Count > 0;
            _breakpoints.Clear();
            _functionBreakpoints.Clear();
            _statuses.Clear();
        }

        Persist();
        foreach (var file in affectedFiles)
        {
            FileBreakpointsChanged?.Invoke(this, file);
        }

        if (hadFunctions)
        {
            FunctionBreakpointsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public FunctionBreakpointSpec AddOrUpdateFunctionBreakpoint(FunctionBreakpointSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        lock (_sync)
        {
            var idx = _functionBreakpoints.FindIndex(f =>
                string.Equals(f.Id, spec.Id, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0)
            {
                _functionBreakpoints[idx] = spec;
            }
            else
            {
                _functionBreakpoints.Add(spec);
            }
        }

        Persist();
        FunctionBreakpointsChanged?.Invoke(this, EventArgs.Empty);
        return spec;
    }

    public bool RemoveFunctionBreakpoint(string id)
    {
        bool removed;
        lock (_sync)
        {
            removed = _functionBreakpoints.RemoveAll(f =>
                string.Equals(f.Id, id, StringComparison.OrdinalIgnoreCase)) > 0;
            _statuses.Remove(id);
        }

        if (removed)
        {
            Persist();
            FunctionBreakpointsChanged?.Invoke(this, EventArgs.Empty);
        }

        return removed;
    }

    public void SetExceptionFilterEnabled(string filterId, bool enabled)
    {
        if (string.IsNullOrWhiteSpace(filterId))
        {
            return;
        }

        bool changed;
        lock (_sync)
        {
            changed = enabled
                ? _enabledExceptionFilters.Add(filterId)
                : _enabledExceptionFilters.Remove(filterId);
        }

        if (changed)
        {
            Persist();
            ExceptionFiltersChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public void UpdateStatuses(IEnumerable<BreakpointStatus> statuses)
    {
        lock (_sync)
        {
            foreach (var status in statuses)
            {
                _statuses[status.Id] = status;
            }
        }

        StatusesChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ClearStatuses()
    {
        lock (_sync)
        {
            _statuses.Clear();
        }

        StatusesChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Adjusts breakpoint line numbers in <paramref name="filePath"/> after lines are inserted or removed.
    /// </summary>
    /// <param name="filePath">Edited file path.</param>
    /// <param name="editStartLine">1-based line where the edit began.</param>
    /// <param name="lineDelta">Positive when lines were inserted, negative when deleted.</param>
    public void AdjustLinesForEdit(string filePath, int editStartLine, int lineDelta)
    {
        if (lineDelta == 0 || string.IsNullOrWhiteSpace(filePath))
        {
            return;
        }

        var normalized = NormalizePath(filePath);
        var changed = false;

        lock (_sync)
        {
            for (var i = _breakpoints.Count - 1; i >= 0; i--)
            {
                var bp = _breakpoints[i];
                if (!string.Equals(bp.FilePath, normalized, PathComparison))
                {
                    continue;
                }

                if (lineDelta > 0)
                {
                    if (bp.Line >= editStartLine)
                    {
                        _breakpoints[i] = bp with { Line = bp.Line + lineDelta };
                        changed = true;
                    }
                }
                else
                {
                    var deletedEndLine = editStartLine - lineDelta - 1;
                    if (bp.Line > deletedEndLine)
                    {
                        _breakpoints[i] = bp with { Line = Math.Max(1, bp.Line + lineDelta) };
                        changed = true;
                    }
                    else if (bp.Line >= editStartLine)
                    {
                        _statuses.Remove(bp.Id);
                        _breakpoints.RemoveAt(i);
                        changed = true;
                    }
                }
            }
        }

        if (changed)
        {
            Persist();
            FileBreakpointsChanged?.Invoke(this, normalized);
        }
    }

    public void LoadForWorkspace(string? workspaceRoot)
    {
        List<string> previouslyAffected;
        List<string> newlyAffected;

        lock (_sync)
        {
            _workspaceRoot = workspaceRoot;
            previouslyAffected = _breakpoints.Select(b => b.FilePath).Distinct(PathComparer).ToList();
            _breakpoints.Clear();
            _functionBreakpoints.Clear();
            _enabledExceptionFilters.Clear();
            _statuses.Clear();

            if (!string.IsNullOrWhiteSpace(workspaceRoot))
            {
                var rootNode = ReadDebugJson(workspaceRoot);
                if (rootNode is not null)
                {
                    if (rootNode[BreakpointsKey] is JsonNode bpNode)
                    {
                        var loadedBps = bpNode.Deserialize<List<BreakpointSpec>>(JsonOptions);
                        if (loadedBps is not null)
                        {
                            _breakpoints.AddRange(loadedBps
                                .Where(b => !string.IsNullOrWhiteSpace(b.FilePath) && b.Line >= 1)
                                .Select(b => b with { FilePath = NormalizePath(b.FilePath) }));
                        }
                    }

                    if (rootNode[FunctionBreakpointsKey] is JsonNode fnNode)
                    {
                        var loadedFns = fnNode.Deserialize<List<FunctionBreakpointSpec>>(JsonOptions);
                        if (loadedFns is not null)
                        {
                            _functionBreakpoints.AddRange(loadedFns.Where(f => !string.IsNullOrWhiteSpace(f.Name)));
                        }
                    }

                    if (rootNode[ExceptionFiltersKey] is JsonNode exNode)
                    {
                        var loadedFilters = exNode.Deserialize<List<string>>(JsonOptions);
                        if (loadedFilters is not null)
                        {
                            foreach (var f in loadedFilters.Where(x => !string.IsNullOrWhiteSpace(x)))
                            {
                                _enabledExceptionFilters.Add(f);
                            }
                        }
                    }
                    else
                    {
                        _enabledExceptionFilters.Add("user-unhandled");
                    }
                }
                else
                {
                    _enabledExceptionFilters.Add("user-unhandled");
                }
            }
            else
            {
                _enabledExceptionFilters.Add("user-unhandled");
            }

            newlyAffected = _breakpoints.Select(b => b.FilePath).Distinct(PathComparer).ToList();
        }

        foreach (var file in previouslyAffected.Union(newlyAffected, PathComparer))
        {
            FileBreakpointsChanged?.Invoke(this, file);
        }

        FunctionBreakpointsChanged?.Invoke(this, EventArgs.Empty);
        ExceptionFiltersChanged?.Invoke(this, EventArgs.Empty);
    }

    private void Persist()
    {
        string? root;
        List<BreakpointSpec> bps;
        List<FunctionBreakpointSpec> fns;
        List<string> filters;

        lock (_sync)
        {
            root = _workspaceRoot;
            if (string.IsNullOrWhiteSpace(root))
            {
                return;
            }

            bps = _breakpoints.ToList();
            fns = _functionBreakpoints.ToList();
            filters = _enabledExceptionFilters.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
        }

        UpdateDebugJson(root, obj =>
        {
            obj[BreakpointsKey] = JsonSerializer.SerializeToNode(bps, JsonOptions);
            obj[FunctionBreakpointsKey] = JsonSerializer.SerializeToNode(fns, JsonOptions);
            obj[ExceptionFiltersKey] = JsonSerializer.SerializeToNode(filters, JsonOptions);
        });
    }

    internal static JsonObject? ReadDebugJson(string workspaceRoot)
    {
        try
        {
            var path = GetDebugSettingsPath(workspaceRoot);
            if (!File.Exists(path))
            {
                return null;
            }

            var text = File.ReadAllText(path);
            return JsonNode.Parse(text, documentOptions: new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true
            }) as JsonObject;
        }
        catch
        {
            return null;
        }
    }

    internal static void UpdateDebugJson(string workspaceRoot, Action<JsonObject> mutate)
    {
        try
        {
            var path = GetDebugSettingsPath(workspaceRoot);
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var obj = ReadDebugJson(workspaceRoot) ?? new JsonObject();
            mutate(obj);
            File.WriteAllText(path, obj.ToJsonString(JsonOptions));
        }
        catch
        {
            // Persistence errors must not crash the IDE.
        }
    }

    private static string GetDebugSettingsPath(string workspaceRoot) =>
        Path.Combine(workspaceRoot, ".ns", DebugSettingsFileName);

    private static StringComparison PathComparison =>
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private static StringComparer PathComparer =>
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private static string NormalizePath(string path)
    {
        try
        {
            return Path.GetFullPath(path);
        }
        catch
        {
            return path;
        }
    }
}
