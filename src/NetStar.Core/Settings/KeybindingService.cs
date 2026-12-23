using System.Text.Json;

namespace NetStar.Core.Settings;

public enum KeybindingPreset
{
    VisualStudio,
    Rider,
    VsCode
}

public sealed record KeybindingEntry(string CommandId, string Gesture, string? When = null);

/// <summary>
/// Manages preset-based and user-overridden keybindings persisted to <c>keybindings.json</c>,
/// including duplicate/conflict detection.
/// </summary>
public sealed class KeybindingService
{
    private readonly Dictionary<string, KeybindingEntry> _bindings = new(StringComparer.OrdinalIgnoreCase);

    public KeybindingPreset ActivePreset { get; private set; } = KeybindingPreset.VisualStudio;
    public IReadOnlyCollection<KeybindingEntry> Bindings => _bindings.Values.ToList();
    public event EventHandler? BindingsChanged;

    public KeybindingService()
    {
        ApplyPreset(KeybindingPreset.VisualStudio);
    }

    public void ApplyPreset(KeybindingPreset preset)
    {
        ActivePreset = preset;
        _bindings.Clear();

        var entries = preset switch
        {
            KeybindingPreset.Rider => new[]
            {
                new KeybindingEntry("editor.quickActions", "Alt+Enter"),
                new KeybindingEntry("refactor.rename", "Shift+F6"),
                new KeybindingEntry("refactor.extractMethod", "Ctrl+Alt+M"),
                new KeybindingEntry("refactor.extractInterface", "Ctrl+Shift+R"),
                new KeybindingEntry("refactor.changeSignature", "Ctrl+F6"),
                new KeybindingEntry("editor.formatDocument", "Ctrl+Alt+L"),
                new KeybindingEntry("editor.codeCleanup", "Ctrl+E, Ctrl+C"),
                new KeybindingEntry("editor.expandSelection", "Ctrl+W"),
                new KeybindingEntry("editor.shrinkSelection", "Ctrl+Shift+W")
            },
            KeybindingPreset.VsCode => new[]
            {
                new KeybindingEntry("editor.quickActions", "Ctrl+."),
                new KeybindingEntry("refactor.rename", "F2"),
                new KeybindingEntry("refactor.extractMethod", "Ctrl+Shift+R"),
                new KeybindingEntry("editor.formatDocument", "Shift+Alt+F"),
                new KeybindingEntry("editor.codeCleanup", "Shift+Alt+O"),
                new KeybindingEntry("editor.expandSelection", "Shift+Alt+Right"),
                new KeybindingEntry("editor.shrinkSelection", "Shift+Alt+Left")
            },
            _ => new[]
            {
                new KeybindingEntry("editor.quickActions", "Ctrl+."),
                new KeybindingEntry("refactor.rename", "Ctrl+R, Ctrl+R"),
                new KeybindingEntry("refactor.extractMethod", "Ctrl+R, Ctrl+M"),
                new KeybindingEntry("refactor.extractInterface", "Ctrl+R, Ctrl+I"),
                new KeybindingEntry("refactor.encapsulateField", "Ctrl+R, Ctrl+E"),
                new KeybindingEntry("refactor.removeAndSortUsings", "Ctrl+R, Ctrl+G"),
                new KeybindingEntry("refactor.changeSignature", "Ctrl+R, Ctrl+O"),
                new KeybindingEntry("refactor.safeDelete", "Alt+Delete"),
                new KeybindingEntry("editor.formatDocument", "Ctrl+K, Ctrl+D"),
                new KeybindingEntry("editor.codeCleanup", "Ctrl+K, Ctrl+E"),
                new KeybindingEntry("editor.expandSelection", "Ctrl+W"),
                new KeybindingEntry("editor.shrinkSelection", "Ctrl+Shift+W")
            }
        };

        foreach (var e in entries)
        {
            _bindings[e.CommandId] = e;
        }

        BindingsChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SetBinding(string commandId, string gesture, string? when = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(commandId);
        ArgumentException.ThrowIfNullOrWhiteSpace(gesture);
        _bindings[commandId] = new KeybindingEntry(commandId, gesture.Trim(), when);
        BindingsChanged?.Invoke(this, EventArgs.Empty);
    }

    public string? MatchCommand(string gesture)
    {
        if (string.IsNullOrWhiteSpace(gesture))
        {
            return null;
        }

        var normalized = gesture.Trim();
        foreach (var entry in _bindings.Values)
        {
            if (string.Equals(entry.Gesture, normalized, StringComparison.OrdinalIgnoreCase))
            {
                return entry.CommandId;
            }
        }

        return null;
    }

    public bool IsChordPrefix(string singleKeyGesture)
    {
        if (string.IsNullOrWhiteSpace(singleKeyGesture))
        {
            return false;
        }

        var prefix = singleKeyGesture.Trim() + ",";
        return _bindings.Values.Any(b => b.Gesture.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
    }

    public string? GetGesture(string commandId) =>
        _bindings.TryGetValue(commandId, out var entry) ? entry.Gesture : null;

    public IReadOnlyList<(string Gesture, IReadOnlyList<string> CommandIds)> DetectConflicts() =>
        _bindings.Values
            .GroupBy(b => (b.Gesture.ToUpperInvariant(), b.When ?? string.Empty))
            .Where(g => g.Count() > 1)
            .Select(g => (g.First().Gesture, (IReadOnlyList<string>)g.Select(x => x.CommandId).ToList()))
            .ToList();

    public void SaveToFile(string filePath)
    {
        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var json = JsonSerializer.Serialize(_bindings.Values.ToList(), new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(filePath, json);
    }

    public void LoadOverridesFromFile(string filePath)
    {
        if (!File.Exists(filePath))
        {
            return;
        }

        try
        {
            var entries = JsonSerializer.Deserialize<List<KeybindingEntry>>(File.ReadAllText(filePath));
            if (entries is null)
            {
                return;
            }

            foreach (var e in entries)
            {
                if (!string.IsNullOrWhiteSpace(e.CommandId) && !string.IsNullOrWhiteSpace(e.Gesture))
                {
                    _bindings[e.CommandId] = e;
                }
            }
        }
        catch
        {
            // Keep preset defaults on malformed JSON.
        }
    }
}
