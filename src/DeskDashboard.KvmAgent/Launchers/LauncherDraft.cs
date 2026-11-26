namespace DeskDashboard.KvmAgent.Launchers;

/// <summary>What a launcher opens, in plain words (the details pane's subtitle).</summary>
public enum LauncherKind { Program, Shortcut, StoreApp, Link, Folder, Other }

/// <summary>
/// The Launchers page's working copy (Phase 8.4): edits, the two groups (on the panel, in order; under "More"),
/// undo, and what changed since the last save, in words for the save bar. No UI here, so it's testable.
/// Invariant: launchers on the panel come first, in the panel's order; the ones under More follow.
/// </summary>
public sealed class LauncherDraft
{
    private readonly List<Launcher> _items = [];
    private readonly Stack<(List<Launcher> Items, string? Key)> _undo = new();
    private List<Launcher> _saved = [];
    private string? _lastKey;

    public LauncherDraft(IEnumerable<Launcher> saved) => Reset(saved);

    public IReadOnlyList<Launcher> Items => _items;
    public IReadOnlyList<Launcher> Saved => _saved;
    public int PanelCount => _items.Count(l => l.OnPanel);
    public bool Dirty => !_items.SequenceEqual(_saved);
    public bool CanUndo => _undo.Count > 0;

    /// <summary>Raised after every change, undo and reset.</summary>
    public event EventHandler? Changed;

    /// <summary>Starts over from a saved list (after loading, saving, or reverting).</summary>
    public void Reset(IEnumerable<Launcher> saved)
    {
        _saved = Ordered(saved).ToList();
        _items.Clear();
        _items.AddRange(_saved);
        _undo.Clear();
        _lastKey = null;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The draft was saved as it is: it becomes the baseline.</summary>
    public void MarkSaved() => Reset([.. _items]);

    public int IndexOf(string id) => _items.FindIndex(l => string.Equals(l.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Changes one launcher. Edits with the same <paramref name="coalesce"/> key in a row (typing in one field) are one
    /// undo step.
    /// </summary>
    public void Update(string id, Func<Launcher, Launcher> change, string? coalesce = null)
    {
        var i = IndexOf(id);
        if (i < 0) return;
        var next = change(_items[i]) with { Id = _items[i].Id, OnPanel = _items[i].OnPanel };
        if (next == _items[i]) return;
        var key = coalesce is null ? null : $"{id}|{coalesce}";
        Remember(key);
        _items[i] = next;
        Done();
    }

    /// <summary>Adds a launcher with a fresh id; on the panel, after the others there. Returns it.</summary>
    public Launcher Add(string name, string target, bool onPanel = true)
    {
        Remember(null);
        var launcher = new Launcher { Id = LauncherStore.NewId(name, _items.Select(l => l.Id)), Name = name, Target = target, OnPanel = onPanel };
        var at = onPanel ? PanelCount : _items.Count;
        _items.Insert(at, launcher);
        Done();
        return launcher;
    }

    public void Remove(string id)
    {
        var i = IndexOf(id);
        if (i < 0) return;
        Remember(null);
        _items.RemoveAt(i);
        Done();
    }

    /// <summary>
    /// Moves a launcher to a group and a position in it (drag and drop): <paramref name="position"/> counts within
    /// the target group, clamped.
    /// </summary>
    public void Move(string id, bool onPanel, int position)
    {
        var i = IndexOf(id);
        if (i < 0) return;
        var moving = _items[i] with { OnPanel = onPanel };
        var rest = _items.Where((_, k) => k != i).ToList();
        var groupStart = onPanel ? 0 : rest.Count(l => l.OnPanel);
        var groupSize = rest.Count(l => l.OnPanel == onPanel);
        var at = groupStart + Math.Clamp(position, 0, groupSize);
        rest.Insert(at, moving);
        if (rest.SequenceEqual(_items)) return;
        Remember(null);
        _items.Clear();
        _items.AddRange(rest);
        Done();
    }

    /// <summary>Up or down within its group (keyboard and the row menu).</summary>
    public void MoveBy(string id, int delta)
    {
        var i = IndexOf(id);
        if (i < 0) return;
        var l = _items[i];
        var position = _items.Take(i).Count(x => x.OnPanel == l.OnPanel) + delta;
        if (position < 0 || position >= _items.Count(x => x.OnPanel == l.OnPanel)) return;
        Move(id, l.OnPanel, position);
    }

    public void Undo()
    {
        if (_undo.Count == 0) return;
        var (items, _) = _undo.Pop();
        _items.Clear();
        _items.AddRange(items);
        _lastKey = null;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void Remember(string? key)
    {
        if (key is not null && key == _lastKey) return; // still typing in the same field
        _undo.Push(([.. _items], key));
        _lastKey = key;
    }

    private void Done() => Changed?.Invoke(this, EventArgs.Empty);

    private static IEnumerable<Launcher> Ordered(IEnumerable<Launcher> list)
    {
        var all = list.ToList();
        return all.Where(l => l.OnPanel).Concat(all.Where(l => !l.OnPanel));
    }

    /// <summary>What changed since the save, one line per thing ("Renamed "Code" to "VS Code"", "Moved Spotify under More").</summary>
    public IReadOnlyList<string> Changes()
    {
        var lines = new List<string>();
        var saved = _saved.ToDictionary(l => l.Id, StringComparer.OrdinalIgnoreCase);
        var now = _items.ToDictionary(l => l.Id, StringComparer.OrdinalIgnoreCase);
        foreach (var l in _items.Where(l => !saved.ContainsKey(l.Id))) lines.Add($"Added {l.Name}");
        foreach (var l in _saved.Where(l => !now.ContainsKey(l.Id))) lines.Add($"Removed {l.Name}");
        foreach (var l in _items)
        {
            if (!saved.TryGetValue(l.Id, out var was)) continue;
            if (was.Name != l.Name) lines.Add($"Renamed \"{was.Name}\" to \"{l.Name}\"");
            if (was.OnPanel != l.OnPanel) lines.Add(l.OnPanel ? $"Moved {l.Name} onto the panel" : $"Moved {l.Name} under More");
            if ((was with { Name = l.Name, OnPanel = l.OnPanel }) != l) lines.Add($"Changed {l.Name}");
        }
        var savedOrder = _saved.Where(l => l.OnPanel && now.TryGetValue(l.Id, out var n) && n.OnPanel).Select(l => l.Id);
        var nowOrder = _items.Where(l => l.OnPanel && saved.TryGetValue(l.Id, out var s) && s.OnPanel).Select(l => l.Id);
        if (!savedOrder.SequenceEqual(nowOrder, StringComparer.OrdinalIgnoreCase)) lines.Add("Changed the panel's order");
        return lines;
    }

    /// <summary>What the panel's PC Controls page shows: as many tiles as fit, the last becoming "More" when some don't (the widget's rule).</summary>
    public static (IReadOnlyList<Launcher> Tiles, int More) Preview(IReadOnlyList<Launcher> items, int capacity = 8)
    {
        var onPanel = items.Where(l => l.OnPanel).Take(capacity).ToList();
        var fitsAll = onPanel.Count <= capacity && onPanel.Count == items.Count;
        var shown = fitsAll ? onPanel : onPanel.Take(Math.Max(0, capacity - 1)).ToList();
        return (shown, fitsAll ? 0 : items.Count - shown.Count);
    }

    public static LauncherKind Kind(string target)
    {
        var t = Environment.ExpandEnvironmentVariables(target.Trim());
        if (t.StartsWith(@"shell:AppsFolder\", StringComparison.OrdinalIgnoreCase)) return LauncherKind.StoreApp;
        if (t.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) return LauncherKind.Shortcut;
        if (t.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return LauncherKind.Program;
        if (Uri.TryCreate(t, UriKind.Absolute, out var uri) && !uri.IsFile && uri.Scheme.Length > 1) return LauncherKind.Link;
        if (Directory.Exists(t) || t.EndsWith('\\')) return LauncherKind.Folder;
        return LauncherKind.Other;
    }

    public static string KindWords(LauncherKind kind) => kind switch
    {
        LauncherKind.Program => "Program",
        LauncherKind.Shortcut => "Shortcut",
        LauncherKind.StoreApp => "App",
        LauncherKind.Link => "Link",
        LauncherKind.Folder => "Folder",
        _ => "Opens",
    };

    /// <summary>Null if <paramref name="text"/> is a full link (https://…, zoommtg://…), else what's wrong.</summary>
    public static string? LinkProblem(string text)
    {
        var t = text.Trim();
        if (t.Length == 0) return "Type or paste an address.";
        if (!Uri.TryCreate(t, UriKind.Absolute, out var uri) || uri.IsFile || uri.Scheme.Length < 2)
            return t.Contains('.') && !t.Contains("://") ? "Add https:// at the start." : "That isn't a full address: include https:// or the app's scheme (zoommtg://…).";
        if (uri.Scheme is "http" or "https" && uri.Host.Length == 0) return "The address needs a host, such as example.com.";
        return null;
    }

    /// <summary>A name for a new link: its host without "www.", else the scheme ("zoommtg").</summary>
    public static string LinkName(string url) =>
        Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)
            ? uri.Host is { Length: > 0 } h ? (h.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? h[4..] : h) : uri.Scheme
            : url;
}
