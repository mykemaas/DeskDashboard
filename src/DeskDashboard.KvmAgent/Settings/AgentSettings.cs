using System.IO.Compression;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DeskDashboard.KvmAgent.Settings;

/// <summary>
/// Writes the agent's appsettings.json for the Settings page (Phase 8.3): reads the file fresh, applies one change to
/// the <c>Agent</c> section, validates the result, keeps the previous file as <c>.bak</c>, and replaces the file in one
/// move so a crash never leaves half a file. Other sections and unknown keys are kept as they were.
/// </summary>
public static class AgentSettingsFile
{
    private static readonly JsonSerializerOptions Write = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, // "Ctrl+Alt+Win+K", not "Ctrl+Alt…"
    };

    /// <summary>Applies <paramref name="change"/> to the file's options; returns the saved options, or the problems (and writes nothing).</summary>
    public static (AgentOptions? Saved, IReadOnlyList<string> Problems) Update(string path, Action<AgentOptions> change)
    {
        var (current, _, _) = AgentOptions.Load(path);
        if (current is null) return (null, [$"{path} doesn't exist."]);
        change(current);
        var problems = current.Validate();
        if (problems.Count > 0) return (null, problems);

        var root = (File.Exists(path) ? JsonNode.Parse(File.ReadAllText(path), documentOptions: new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) : null) as JsonObject ?? [];
        if (root[AgentOptions.SectionName] is not JsonObject agent) root[AgentOptions.SectionName] = agent = [];
        agent["MachineId"] = current.MachineId;
        agent["DisplayName"] = current.DisplayName;
        agent["DashboardUrl"] = current.DashboardUrl;
        agent["Token"] = current.Token;
        agent["HeartbeatSeconds"] = current.HeartbeatSeconds;
        agent["PollSeconds"] = current.PollSeconds;
        agent["DebounceMilliseconds"] = current.DebounceMilliseconds;
        agent["ToggleHotkey"] = current.ToggleHotkey;
        agent["ShowTrayIcon"] = current.ShowTrayIcon;
        agent["Devices"] = new JsonArray(current.Devices.Select(d => (JsonNode)new JsonObject { ["Role"] = d.Role, ["Vid"] = d.Vid, ["Pid"] = d.Pid }).ToArray());

        var temp = path + ".tmp";
        File.WriteAllText(temp, root.ToJsonString(Write));
        if (File.Exists(path)) File.Replace(temp, path, path + ".bak", ignoreMetadataErrors: true);
        else File.Move(temp, path);
        return (current, []);
    }

    /// <summary>Copies every setting from <paramref name="from"/> onto the live options the agent runs with.</summary>
    public static void CopyTo(AgentOptions from, AgentOptions live)
    {
        live.DisplayName = from.DisplayName;
        live.DashboardUrl = from.DashboardUrl;
        live.Token = from.Token;
        live.HeartbeatSeconds = from.HeartbeatSeconds;
        live.PollSeconds = from.PollSeconds;
        live.DebounceMilliseconds = from.DebounceMilliseconds;
        live.ToggleHotkey = from.ToggleHotkey;
        live.ShowTrayIcon = from.ShowTrayIcon;
        live.Devices = [.. from.Devices]; // a new list: the USB poll reads it from another thread
    }

    /// <summary>"••••••••3fQk": enough to recognise a token, not to use it.</summary>
    public static string Mask(string token) => token.Length <= 4 ? new string('•', token.Length) : new string('•', 8) + token[^4..];
}

/// <summary>Hotkey text as the config stores it: modifiers in a fixed order (Ctrl, Alt, Shift, Win), then one key.</summary>
public static class HotkeyText
{
    public const string Default = "Ctrl+Alt+Win+K";

    /// <summary>The text for a recorded chord, or null while only modifiers are down. Digits are "0"–"9", letters upper case.</summary>
    public static string? From(bool ctrl, bool alt, bool shift, bool win, string? key)
    {
        if (string.IsNullOrEmpty(key) || IsModifier(key)) return null;
        var name = key.Length == 2 && key[0] == 'D' && char.IsDigit(key[1]) ? key[1..] : key.Length == 1 ? key.ToUpperInvariant() : key;
        var parts = new List<string>();
        if (ctrl) parts.Add("Ctrl");
        if (alt) parts.Add("Alt");
        if (shift) parts.Add("Shift");
        if (win) parts.Add("Win");
        parts.Add(name);
        return string.Join('+', parts);
    }

    /// <summary>Why a recorded chord can't be the hotkey, or null if it can.</summary>
    public static string? Problem(string text)
    {
        var parts = text.Split('+');
        if (Hotkey.Parse(text) is null)
            return parts.Length == 1 ? "Add Ctrl, Alt, Shift or Win: a single key would be taken from every app." : $"{parts[^1]} can't be used in a hotkey.";
        var mods = parts[..^1];
        if (mods is ["Shift"] || mods.Length == 0) return "Shift alone isn't enough: add Ctrl, Alt or Win.";
        return null;
    }

    public static bool IsModifier(string key) => key is "LeftCtrl" or "RightCtrl" or "LeftAlt" or "RightAlt" or "LeftShift" or "RightShift"
        or "LWin" or "RWin" or "ControlKey" or "ShiftKey" or "Menu" or "LControlKey" or "RControlKey" or "LShiftKey" or "RShiftKey" or "LMenu" or "RMenu";
}

/// <summary>How each KVM device role reads in the UI.</summary>
public static class DeviceRoles
{
    public static readonly (string Role, string Label)[] All =
    [
        ("Hub", "Keyboard and mouse"), ("Keyboard", "Keyboard"), ("Mouse", "Mouse"), ("Receiver", "Mouse (receiver)"),
    ];

    public static string Label(string role) => All.FirstOrDefault(r => r.Role.Equals(role, StringComparison.OrdinalIgnoreCase)).Label ?? role;

    /// <summary>A first guess from the device's name; the user can change it.</summary>
    public static string Guess(string name) =>
        name.Contains("hub", StringComparison.OrdinalIgnoreCase) ? "Hub" :
        name.Contains("keyboard", StringComparison.OrdinalIgnoreCase) ? "Keyboard" :
        name.Contains("receiver", StringComparison.OrdinalIgnoreCase) || name.Contains("mouse", StringComparison.OrdinalIgnoreCase) ? "Receiver" :
        "Hub";
}

/// <summary>Where the Find devices guide is.</summary>
public enum DiscoveryStage { SwitchAway, SettlingAway, SwitchBack, SettlingBack, Done, NothingMoved }

/// <summary>
/// The guided <c>KvmAgent discover</c> (agent design 08 § D), as a state machine fed USB snapshots: the devices here at
/// the start; the KVM switched away (the set changes, then stays the same for <see cref="Settle"/>); switched back
/// (the same). Whatever left and came back is the KVM. No timers or WMI here, so it's testable.
/// </summary>
public sealed class DeviceDiscovery
{
    public DeviceDiscovery(IReadOnlyDictionary<string, UsbDevice> start, TimeSpan? settle = null)
    {
        _start = start;
        _last = start;
        Settle = settle ?? TimeSpan.FromSeconds(4);
    }

    public TimeSpan Settle { get; }
    public DiscoveryStage Stage { get; private set; } = DiscoveryStage.SwitchAway;

    private readonly IReadOnlyDictionary<string, UsbDevice> _start;
    private IReadOnlyDictionary<string, UsbDevice> _last;
    private DateTimeOffset _changedAt;
    private IReadOnlyDictionary<string, UsbDevice>? _away;

    /// <summary>The devices that left and came back (one per USB id), with a guessed role. Set when <see cref="Stage"/> is Done.</summary>
    public IReadOnlyList<(UsbDevice Device, string Role)> Moved { get; private set; } = [];

    public DiscoveryStage Feed(IReadOnlyDictionary<string, UsbDevice> now, DateTimeOffset at)
    {
        var changed = !SameKeys(now, _last);
        if (changed) { _last = now; _changedAt = at; }
        switch (Stage)
        {
            case DiscoveryStage.SwitchAway when changed && !SameKeys(now, _start):
                Stage = DiscoveryStage.SettlingAway;
                break;
            case DiscoveryStage.SettlingAway when !changed && at - _changedAt >= Settle:
                _away = now;
                Stage = SameKeys(now, _start) ? DiscoveryStage.SwitchAway : DiscoveryStage.SwitchBack;
                break;
            case DiscoveryStage.SwitchBack when changed:
                Stage = DiscoveryStage.SettlingBack;
                break;
            case DiscoveryStage.SettlingBack when !changed && at - _changedAt >= Settle:
                var left = _start.Keys.Except(_away!.Keys, StringComparer.OrdinalIgnoreCase);
                var back = now.Keys.Except(_away.Keys, StringComparer.OrdinalIgnoreCase).ToHashSet(StringComparer.OrdinalIgnoreCase);
                Moved = left.Where(back.Contains).Select(id => _start[id]).DistinctBy(d => d.VidPid).OrderBy(d => d.VidPid)
                    .Select(d => (d, DeviceRoles.Guess(d.Name))).ToList();
                Stage = Moved.Count > 0 ? DiscoveryStage.Done : DiscoveryStage.NothingMoved;
                break;
        }
        return Stage;
    }

    private static bool SameKeys(IReadOnlyDictionary<string, UsbDevice> a, IReadOnlyDictionary<string, UsbDevice> b) =>
        a.Count == b.Count && a.Keys.All(k => b.ContainsKey(k));
}

/// <summary>The connection settings in a downloaded agent package (the zip from the admin site, or its appsettings.json).</summary>
public sealed record PackageSettings(string MachineId, string DisplayName, string DashboardUrl, string Token)
{
    /// <summary>Reads a .zip (its *appsettings.json) or a .json file. Throws with a plain message when it isn't a package.</summary>
    public static PackageSettings Read(string path)
    {
        string json;
        if (path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            using var zip = ZipFile.OpenRead(path);
            var entry = zip.Entries.FirstOrDefault(e => e.Name.EndsWith("appsettings.json", StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidDataException("That zip has no appsettings.json: download this PC's package from the admin site's KVM page.");
            using var reader = new StreamReader(entry.Open());
            json = reader.ReadToEnd();
        }
        else json = File.ReadAllText(path);

        JsonNode? agent;
        try { agent = JsonNode.Parse(json, documentOptions: new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true })?[AgentOptions.SectionName]; }
        catch (JsonException) { throw new InvalidDataException("That file isn't an agent package (not JSON)."); }
        string Get(string name) => agent?[name]?.GetValue<string>() ?? "";
        var settings = new PackageSettings(Get("MachineId"), Get("DisplayName"), Get("DashboardUrl"), Get("Token"));
        if (settings.MachineId.Length == 0 || settings.DashboardUrl.Length == 0 || settings.Token.Length == 0)
            throw new InvalidDataException("That file doesn't have the agent's address and token.");
        return settings;
    }
}
