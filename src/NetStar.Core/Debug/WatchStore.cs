using System.Text.Json;
using System.Text.Json.Nodes;

namespace NetStar.Core.Debug;

/// <summary>
/// Manages debug Watch expressions persisted in <c>&lt;workspaceRoot&gt;/.ns/debug.json</c>.
/// </summary>
public sealed class WatchStore
{
    private const string WatchesKey = "watches";

    private readonly object _sync = new();
    private readonly List<string> _expressions = [];
    private string? _workspaceRoot;

    public event EventHandler? WatchesChanged;

    public IReadOnlyList<string> Expressions
    {
        get
        {
            lock (_sync)
            {
                return _expressions.ToList();
            }
        }
    }

    public bool Add(string expression)
    {
        if (string.IsNullOrWhiteSpace(expression))
        {
            return false;
        }

        var trimmed = expression.Trim();
        lock (_sync)
        {
            if (_expressions.Contains(trimmed, StringComparer.Ordinal))
            {
                return false;
            }

            _expressions.Add(trimmed);
        }

        Persist();
        WatchesChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public bool Update(int index, string expression)
    {
        if (string.IsNullOrWhiteSpace(expression))
        {
            return false;
        }

        var trimmed = expression.Trim();
        lock (_sync)
        {
            if (index < 0 || index >= _expressions.Count)
            {
                return false;
            }

            _expressions[index] = trimmed;
        }

        Persist();
        WatchesChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public bool Remove(string expression)
    {
        bool removed;
        lock (_sync)
        {
            removed = _expressions.Remove(expression);
        }

        if (removed)
        {
            Persist();
            WatchesChanged?.Invoke(this, EventArgs.Empty);
        }

        return removed;
    }

    public void Clear()
    {
        bool hadItems;
        lock (_sync)
        {
            hadItems = _expressions.Count > 0;
            _expressions.Clear();
        }

        if (hadItems)
        {
            Persist();
            WatchesChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public void LoadForWorkspace(string? workspaceRoot)
    {
        lock (_sync)
        {
            _workspaceRoot = workspaceRoot;
            _expressions.Clear();

            if (!string.IsNullOrWhiteSpace(workspaceRoot))
            {
                var obj = BreakpointStore.ReadDebugJson(workspaceRoot);
                if (obj?[WatchesKey] is JsonNode node)
                {
                    var loaded = node.Deserialize<List<string>>();
                    if (loaded is not null)
                    {
                        _expressions.AddRange(loaded.Where(x => !string.IsNullOrWhiteSpace(x)));
                    }
                }
            }
        }

        WatchesChanged?.Invoke(this, EventArgs.Empty);
    }

    private void Persist()
    {
        string? root;
        List<string> snapshot;
        lock (_sync)
        {
            root = _workspaceRoot;
            if (string.IsNullOrWhiteSpace(root))
            {
                return;
            }

            snapshot = _expressions.ToList();
        }

        BreakpointStore.UpdateDebugJson(root, obj =>
        {
            obj[WatchesKey] = JsonSerializer.SerializeToNode(snapshot);
        });
    }
}
