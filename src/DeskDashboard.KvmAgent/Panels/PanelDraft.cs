using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using DeskDashboard.Contracts;
using DeskDashboard.KvmAgent.Actions;
using DeskDashboard.KvmAgent.Launchers;

namespace DeskDashboard.KvmAgent.Panels;

/// <summary>
/// The Panels page's working copy (Phase 8.5): profiles and their buttons, undo, and what changed since the save.
/// Profiles hold lists and JSON, so "changed" is decided on their JSON, not on record equality. No UI here.
/// </summary>
public sealed class PanelDraft
{
    private readonly List<PanelProfile> _items = [];
    private readonly Stack<(List<PanelProfile> Items, string? Key)> _undo = new();
    private List<PanelProfile> _saved = [];
    private string _savedJson = "[]";
    private string? _lastKey;

    public PanelDraft(IEnumerable<PanelProfile> saved) => Reset(saved);

    public IReadOnlyList<PanelProfile> Items => _items;
    public IReadOnlyList<PanelProfile> Saved => _saved;
    public bool Dirty => Json(_items) != _savedJson;
    public bool CanUndo => _undo.Count > 0;

    public event EventHandler? Changed;

    public void Reset(IEnumerable<PanelProfile> saved)
    {
        _saved = saved.Select(Copy).ToList();
        _savedJson = Json(_saved);
        _items.Clear();
        _items.AddRange(_saved.Select(Copy));
        _undo.Clear();
        _lastKey = null;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void MarkSaved() => Reset([.. _items]);

    /// <summary>True when the saved file's profiles are these (a reload of our own save).</summary>
    public bool SameAsSaved(IEnumerable<PanelProfile> profiles) => Json(profiles) == _savedJson;

    public int IndexOf(string id) => _items.FindIndex(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));
    public PanelProfile? Find(string id) => IndexOf(id) is >= 0 and var i ? _items[i] : null;

    // ---- profiles

    /// <summary>Adds a copy of <paramref name="template"/> (a template, a blank profile, one from a running app) with a fresh id.</summary>
    public PanelProfile Add(PanelProfile template)
    {
        Remember(null);
        var id = LauncherStore.NewId(template.Id.Length > 0 ? template.Id : template.Name, _items.Select(p => p.Id));
        var p = Copy(template) with { Id = id };
        _items.Add(p);
        Done();
        return p;
    }

    public PanelProfile Duplicate(string id)
    {
        var p = Find(id) ?? throw new ArgumentException("No such profile.", nameof(id));
        return Add(p with { Id = p.Id + "-copy", Name = p.Name + " (copy)" });
    }

    public void Remove(string id)
    {
        var i = IndexOf(id);
        if (i < 0) return;
        Remember(null);
        _items.RemoveAt(i);
        Done();
    }

    public void Update(string id, Func<PanelProfile, PanelProfile> change, string? coalesce = null)
    {
        var i = IndexOf(id);
        if (i < 0) return;
        var next = change(Copy(_items[i])) with { Id = _items[i].Id };
        if (Json(next) == Json(_items[i])) return;
        Remember(coalesce is null ? null : $"{id}|{coalesce}");
        _items[i] = next;
        Done();
    }

    // ---- buttons (a flat list with each button's tab; written back as Buttons or Groups)

    public static IReadOnlyList<(string Group, PanelButton Button)> Buttons(PanelProfile p) =>
        p.AllGroups.SelectMany(g => g.Buttons.Select(b => (g.Name, b))).ToList();

    /// <summary>Tab names in order (empty when the panel has one page).</summary>
    public static IReadOnlyList<string> Tabs(PanelProfile p) => p.Groups is { Count: > 0 } g ? g.Select(x => x.Name).ToList() : [];

    private static PanelProfile WithButtons(PanelProfile p, IReadOnlyList<(string Group, PanelButton Button)> buttons)
    {
        if (!buttons.Any(b => b.Group.Length > 0)) return p with { Buttons = [.. buttons.Select(b => b.Button)], Groups = null };
        // Tabs keep the order they first appear in; a button with no tab joins the first one.
        var first = buttons.First(b => b.Group.Length > 0).Group;
        var groups = buttons.GroupBy(b => b.Group.Length > 0 ? b.Group : first)
            .Select(g => new PanelGroup { Name = g.Key, Buttons = [.. g.Select(b => b.Button)] }).ToList();
        return p with { Buttons = null, Groups = groups };
    }

    public PanelButton AddButton(string profileId, string group = "")
    {
        var p = Find(profileId) ?? throw new ArgumentException("No such profile.", nameof(profileId));
        var list = Buttons(p).ToList();
        var b = new PanelButton { Id = LauncherStore.NewId("button", list.Select(x => x.Button.Id)), Label = "New button", Action = new JsonObject { ["Keys"] = "" } };
        var at = group.Length == 0 ? list.Count : list.FindLastIndex(x => x.Group == group) + 1;
        list.Insert(at <= 0 ? list.Count : at, (group, b));
        Update(profileId, x => WithButtons(x, list));
        return b;
    }

    public PanelButton DuplicateButton(string profileId, string buttonId)
    {
        var p = Find(profileId)!;
        var list = Buttons(p).ToList();
        var i = list.FindIndex(x => x.Button.Id == buttonId);
        var (group, src) = list[i];
        var copy = src with { Id = LauncherStore.NewId(src.Id, list.Select(x => x.Button.Id)), Label = src.Label, Action = src.Action?.DeepClone() as JsonObject };
        list.Insert(i + 1, (group, copy));
        Update(profileId, x => WithButtons(x, list));
        return copy;
    }

    public void UpdateButton(string profileId, string buttonId, Func<string, PanelButton, (string Group, PanelButton Button)> change, string? coalesce = null) =>
        Update(profileId, p =>
        {
            var list = Buttons(p).ToList();
            var i = list.FindIndex(x => x.Button.Id == buttonId);
            if (i < 0) return p;
            var (g, b) = change(list[i].Group, list[i].Button);
            list[i] = (g.Trim(), b with { Id = buttonId });
            return WithButtons(p, list);
        }, coalesce is null ? null : $"{buttonId}|{coalesce}");

    /// <summary>All buttons on one page again (a button can't be outside the tabs once there are tabs).</summary>
    public void ClearTabs(string profileId) =>
        Update(profileId, p => WithButtons(p, Buttons(p).Select(x => ("", x.Button)).ToList()));

    public void RemoveButton(string profileId, string buttonId) =>
        Update(profileId, p => WithButtons(p, Buttons(p).Where(x => x.Button.Id != buttonId).ToList()));

    /// <summary>Moves a button before <paramref name="beforeId"/> (null: to the end), taking that button's tab.</summary>
    public void MoveButton(string profileId, string buttonId, string? beforeId)
    {
        if (buttonId == beforeId) return;
        Update(profileId, p =>
        {
            var list = Buttons(p).ToList();
            var i = list.FindIndex(x => x.Button.Id == buttonId);
            if (i < 0) return p;
            var moving = list[i];
            list.RemoveAt(i);
            var at = beforeId is null ? list.Count : list.FindIndex(x => x.Button.Id == beforeId);
            if (at < 0) at = list.Count;
            var group = beforeId is null ? (list.Count > 0 ? list[^1].Group : moving.Group) : list[at].Group;
            list.Insert(at, (group, moving.Button));
            return WithButtons(p, list);
        });
    }

    public void MoveButtonBy(string profileId, string buttonId, int delta)
    {
        var list = Buttons(Find(profileId)!).ToList();
        var i = list.FindIndex(x => x.Button.Id == buttonId);
        var j = i + delta;
        if (i < 0 || j < 0 || j >= list.Count) return;
        MoveButton(profileId, buttonId, delta < 0 ? list[j].Button.Id : j + 1 < list.Count ? list[j + 1].Button.Id : null);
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
        if (key is not null && key == _lastKey) return;
        _undo.Push((_items.Select(Copy).ToList(), key));
        _lastKey = key;
    }

    private void Done() => Changed?.Invoke(this, EventArgs.Empty);

    /// <summary>"Zoom meeting › Mute", "Added Teams", "Removed VS Code", "Zoom meeting › when it shows".</summary>
    public IReadOnlyList<string> Changes()
    {
        var lines = new List<string>();
        var saved = _saved.ToDictionary(p => p.Id, StringComparer.OrdinalIgnoreCase);
        var now = _items.Select(p => p.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var p in _items)
        {
            if (!saved.TryGetValue(p.Id, out var was)) { lines.Add($"Added {p.Name}"); continue; }
            if (Json(p) == Json(was)) continue;
            var before = Buttons(was).ToDictionary(x => x.Button.Id);
            var after = Buttons(p).ToDictionary(x => x.Button.Id);
            foreach (var (id, (_, b)) in after)
                if (!before.TryGetValue(id, out var o)) lines.Add($"{p.Name} › added {b.Label}");
                else if (Json(o.Button) != Json(b) || o.Group != after[id].Group) lines.Add($"{p.Name} › {b.Label}");
            foreach (var (id, (_, b)) in before) if (!after.ContainsKey(id)) lines.Add($"{p.Name} › removed {b.Label}");
            if (!before.Keys.Where(after.ContainsKey).SequenceEqual(after.Keys.Where(before.ContainsKey))) lines.Add($"{p.Name} › button order");
            if (Json(was.Match) != Json(p.Match) || was.Priority != p.Priority || was.Game != p.Game) lines.Add($"{p.Name} › when it shows");
            if (was.Name != p.Name || was.HeaderNote != p.HeaderNote || was.Hint != p.Hint || was.NotifyWhenNotSelected != p.NotifyWhenNotSelected)
                lines.Add(was.Name != p.Name ? $"Renamed \"{was.Name}\" to \"{p.Name}\"" : $"{p.Name} › details");
        }
        foreach (var p in _saved.Where(p => !now.Contains(p.Id))) lines.Add($"Removed {p.Name}");
        if (!_saved.Select(p => p.Id).Where(now.Contains).SequenceEqual(_items.Select(p => p.Id).Where(saved.ContainsKey), StringComparer.OrdinalIgnoreCase))
            lines.Add("Profile order");
        return lines;
    }

    private static string Json<T>(T value) => JsonSerializer.Serialize(value, LauncherStore.Json);

    /// <summary>A deep copy (lists and JSON included), so editing never touches the saved copy or a template.</summary>
    public static PanelProfile Copy(PanelProfile p) => JsonSerializer.Deserialize<PanelProfile>(Json(p), LauncherStore.Json)!;

    // ---- words

    /// <summary>"Zoom.exe · while open, in a call" (the profile list and header).</summary>
    public static string When(PanelProfile p)
    {
        var m = p.Match;
        var parts = new List<string> { m.Process.Length > 0 ? m.Process : "no app yet" };
        parts.Add(m.Mode == MatchMode.WindowExists ? "while open" : "while in front");
        if (m.MicInUse) parts[^1] += ", in a call";
        if (p.Game) parts.Add("game");
        return string.Join(" · ", parts);
    }

    /// <summary>"Shows while Zoom.exe is open and using the microphone".</summary>
    public static string WhenSentence(PanelProfile p)
    {
        var m = p.Match;
        if (m.Process.Length == 0) return "Choose the app it's for (When it shows)";
        var s = $"Shows while {m.Process} is {(m.Mode == MatchMode.WindowExists ? "open" : "in front")}";
        if (m.MicInUse) s += " and using the microphone";
        return s;
    }
}

/// <summary>
/// A button's action as the editor sees it: one type and value (or steps), the focus options, the timing, and any
/// other keys from the file kept as they were. <see cref="ToJson"/> writes the type first, as written by hand.
/// </summary>
public sealed record ButtonAction
{
    public ActionKind Kind { get; init; } = ActionKind.Keys;
    public string Value { get; init; } = "";
    public IReadOnlyList<ButtonAction> Steps { get; init; } = [];
    public bool Focus { get; init; }
    public bool RestoreFocus { get; init; }
    public int? DelayMs { get; init; }
    public int? CharDelayMs { get; init; }
    public int? FocusSettleMs { get; init; }
    public JsonObject Other { get; init; } = [];

    private static readonly string[] Known = ["Focus", "RestoreFocus", "DelayMs", "CharDelayMs", "FocusSettleMs"];

    public static ButtonAction From(JsonObject? json)
    {
        if (json is null) return new ButtonAction();
        var a = new ButtonAction();
        var other = new JsonObject();
        foreach (var (key, node) in json)
        {
            if (Enum.TryParse<ActionKind>(key, ignoreCase: true, out var kind))
            {
                a = a with
                {
                    Kind = kind,
                    Value = kind == ActionKind.Multi ? "" : node is JsonValue v ? v.ToString() : "",
                    Steps = kind == ActionKind.Multi && node is JsonArray arr ? arr.OfType<JsonObject>().Select(From).ToList() : [],
                };
            }
            else if (!Known.Contains(key, StringComparer.OrdinalIgnoreCase)) other[key] = node?.DeepClone();
        }
        int? Int(string name) => json.TryGetPropertyValue(name, out var n) && n is JsonValue v && v.TryGetValue<int>(out var i) ? i : null;
        return a with
        {
            Focus = json["Focus"] is JsonValue f && f.TryGetValue<string>(out var s) && s.Equals("Profile", StringComparison.OrdinalIgnoreCase),
            RestoreFocus = json["RestoreFocus"] is JsonValue r && r.TryGetValue<bool>(out var rb) && rb,
            DelayMs = Int("DelayMs"),
            CharDelayMs = Int("CharDelayMs"),
            FocusSettleMs = Int("FocusSettleMs"),
            Other = other,
        };
    }

    public JsonObject ToJson()
    {
        var o = new JsonObject();
        if (Kind == ActionKind.Multi) o["Multi"] = new JsonArray(Steps.Select(s => (JsonNode)s.ToJson()).ToArray());
        else if (Kind == ActionKind.Volume && int.TryParse(Value, NumberStyles.None, CultureInfo.InvariantCulture, out var set)) o["Volume"] = set;
        else o[Kind.ToString()] = Value;
        if (Focus) o["Focus"] = "Profile";
        if (Focus && RestoreFocus) o["RestoreFocus"] = true;
        if (DelayMs is { } d) o["DelayMs"] = d;
        if (CharDelayMs is { } c) o["CharDelayMs"] = c;
        if (FocusSettleMs is { } fs) o["FocusSettleMs"] = fs;
        foreach (var (k, v) in Other) o[k] = v?.DeepClone();
        return o;
    }

    /// <summary>Changing the type keeps what still applies (focus, timing) and starts the value over.</summary>
    public ButtonAction WithKind(ActionKind kind) => kind == Kind ? this : this with
    {
        Kind = kind,
        Value = kind switch { ActionKind.Volume => "+5", ActionKind.Mute => "toggle", _ => "" },
        Steps = kind == ActionKind.Multi ? [new ButtonAction()] : [],
    };

    /// <summary>Why it can't run, or null (the action parser's own check).</summary>
    public string? Problem() => AgentAction.Parse(JsonSerializer.SerializeToElement(ToJson())).Error;

    public bool SendsInput => Kind is ActionKind.Keys or ActionKind.Text or ActionKind.Chat || Steps.Any(s => s.SendsInput);

    /// <summary>"Keys Alt+A · focus, then back", "Volume up 5", "3 steps".</summary>
    public string Describe(Func<string, string?>? launcherName = null)
    {
        var what = Kind switch
        {
            ActionKind.Keys => $"Keys {Value}",
            ActionKind.Text => $"Type \"{Short(Value)}\"",
            ActionKind.Chat => $"Chat \"{Short(Value)}\"",
            ActionKind.Launch => $"Open {launcherName?.Invoke(Value) ?? Value}",
            ActionKind.Url => $"Open {Short(Value)}",
            ActionKind.Volume => Value.StartsWith('+') ? $"Volume up {Value[1..]}" : Value.StartsWith('-') ? $"Volume down {Value[1..]}" : $"Volume {Value}",
            ActionKind.Mute => Value.ToLowerInvariant() switch { "on" => "Mute", "off" => "Unmute", _ => "Mute on/off" },
            ActionKind.Multi => $"{Steps.Count} step{(Steps.Count == 1 ? "" : "s")}",
            _ => Kind.ToString(),
        };
        if (Focus && SendsInput) what += RestoreFocus ? " · focus, then back" : " · focus";
        return what;
    }

    private static string Short(string s) => s.Length <= 24 ? s : s[..23] + "…";

    public static string KindWords(ActionKind kind) => kind switch
    {
        ActionKind.Keys => "Press keys",
        ActionKind.Chat => "Type in game chat",
        ActionKind.Text => "Type text",
        ActionKind.Launch => "Open a launcher",
        ActionKind.Url => "Open a web address",
        ActionKind.Volume => "Change the volume",
        ActionKind.Mute => "Mute this PC",
        ActionKind.Multi => "Several steps",
        _ => kind.ToString(),
    };
}

/// <summary>
/// Builds the key recorder's text from the chords pressed (agent design 08 § A): "Ctrl+K, S". In sequence mode each
/// chord is a step; a pause longer than <see cref="Pause"/> ends the recording. No hooks or timers here.
/// </summary>
public sealed class KeySequence(bool sequence, TimeSpan? pause = null)
{
    public TimeSpan Pause { get; } = pause ?? TimeSpan.FromSeconds(1.5);
    private readonly List<string> _chords = [];
    private DateTimeOffset _last;

    public bool Finished { get; private set; }
    public string Text => string.Join(", ", _chords);
    public IReadOnlyList<string> Chords => _chords;

    /// <summary>A chord was pressed (from the hook). Returns false once the recording has ended.</summary>
    public bool Add(string chord, DateTimeOffset at)
    {
        if (Finished) return false;
        if (_chords.Count > 0 && (!sequence || at - _last > Pause))
        {
            if (sequence) { Finished = true; return false; }
            _chords.Clear(); // single chord: the new one replaces it
        }
        _chords.Add(chord);
        _last = at;
        return true;
    }

    /// <summary>Called on a timer: ends a sequence after the pause.</summary>
    public void Tick(DateTimeOffset now)
    {
        if (sequence && _chords.Count > 0 && now - _last > Pause) Finished = true;
    }

    public void Clear()
    {
        _chords.Clear();
        Finished = false;
    }

    /// <summary>A recorded chord as the Keys action writes it: "Return" → "Enter", "Escape" → "Esc", "Oemplus" kept.</summary>
    public static string Normalize(string chord) =>
        string.Join('+', chord.Split('+').Select(p => p switch { "Return" => "Enter", "Escape" => "Esc", "Next" => "PageDown", "Prior" => "PageUp", _ => p }));
}
