using System.Globalization;
using System.Text.Json;

namespace DeskDashboard.KvmAgent.Actions;

public enum ActionKind { Keys, Text, Chat, Launch, Url, Volume, Mute, Multi }

/// <summary>
/// One action from the shared model (plan/11-context-panels.md § Action types): launchers now, context-panel buttons in
/// Phase 5. In JSON an action is an object whose type key carries the value, plus options:
/// <c>{ "Keys": "Ctrl+Shift+M", "DelayMs": 50 }</c>, <c>{ "Text": "gg wp" }</c>, <c>{ "Chat": "…" }</c>,
/// <c>{ "Launch": "vscode" }</c>, <c>{ "Url": "https://…" }</c>, <c>{ "Volume": 40 }</c> or <c>{ "Volume": "+5" }</c>,
/// <c>{ "Mute": "toggle" | "on" | "off" }</c>, <c>{ "Multi": [ … ] }</c>. No loops or timers: one tap, one action.
/// </summary>
public sealed record AgentAction(ActionKind Kind, string Value, IReadOnlyList<AgentAction> Steps, ActionOptions Options)
{
    public const int MaxMultiSteps = 16;

    public static AgentAction Launch(string launcherId) => new(ActionKind.Launch, launcherId, [], ActionOptions.Default);

    /// <summary>Whether the action types into the foreground window (Keys, Text, Chat, or a Multi containing one).</summary>
    public bool SendsInput => Kind is ActionKind.Keys or ActionKind.Text or ActionKind.Chat || Steps.Any(s => s.SendsInput);

    /// <summary>The same action with every Keys/Text/Chat step sent as scan codes (profiles marked "Game").</summary>
    public AgentAction WithScanCodes() => this with
    {
        Options = Kind is ActionKind.Keys or ActionKind.Text or ActionKind.Chat ? Options with { UseScanCodes = true } : Options,
        Steps = Steps.Select(s => s.WithScanCodes()).ToList(),
    };

    /// <summary>Parses one action, or returns why not.</summary>
    public static (AgentAction? Action, string? Error) Parse(JsonElement e, int depth = 0)
    {
        if (e.ValueKind != JsonValueKind.Object) return (null, "An action must be an object, such as { \"Keys\": \"Alt+A\" }.");
        AgentAction? found = null;
        foreach (var p in e.EnumerateObject())
        {
            if (!Enum.TryParse<ActionKind>(p.Name, ignoreCase: true, out var kind)) continue; // an option, not a type
            if (found is not null) return (null, $"An action has one type; found {found.Kind} and {kind}.");
            if (kind == ActionKind.Multi)
            {
                if (depth > 0) return (null, "Multi can't contain another Multi.");
                if (p.Value.ValueKind != JsonValueKind.Array) return (null, "Multi takes a list of actions.");
                var steps = new List<AgentAction>();
                foreach (var s in p.Value.EnumerateArray())
                {
                    var (step, error) = Parse(s, depth + 1);
                    if (step is null) return (null, error);
                    steps.Add(step);
                }
                if (steps.Count is 0 or > MaxMultiSteps) return (null, $"Multi takes 1–{MaxMultiSteps} actions.");
                found = new AgentAction(kind, "", steps, ActionOptions.Default);
                continue;
            }
            var value = p.Value.ValueKind switch
            {
                JsonValueKind.String => p.Value.GetString()!,
                JsonValueKind.Number => p.Value.GetRawText(),
                _ => null,
            };
            if (string.IsNullOrWhiteSpace(value)) return (null, $"{kind} needs a value.");
            found = new AgentAction(kind, value, [], ActionOptions.Default);
        }
        if (found is null) return (null, $"No action type; use one of {string.Join(", ", Enum.GetNames<ActionKind>())}.");
        var options = ActionOptions.From(e);
        var checkError = Check(found.Kind, found.Value);
        return checkError is null ? (found with { Options = options }, null) : (null, checkError);
    }

    private static string? Check(ActionKind kind, string value) => kind switch
    {
        ActionKind.Volume when !TryVolume(value, out _, out _) => "Volume is 0–100, or a step such as \"+5\" or \"-5\".",
        ActionKind.Mute when value.ToLowerInvariant() is not ("toggle" or "on" or "off") => "Mute is \"toggle\", \"on\" or \"off\".",
        ActionKind.Url when !Uri.TryCreate(value, UriKind.Absolute, out _) => "Url must be an absolute address.",
        ActionKind.Keys when KeyChord.ParseSequence(value) is null => $"Can't read the keys \"{value}\" (e.g. \"Ctrl+Shift+M\" or \"4, V\").",
        _ => null,
    };

    /// <summary>"40" → set 40; "+5"/"-5" → step.</summary>
    public static bool TryVolume(string value, out int amount, out bool isStep)
    {
        isStep = value.StartsWith('+') || value.StartsWith('-');
        return int.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out amount) && (isStep ? amount is >= -100 and <= 100 : amount is >= 0 and <= 100);
    }
}

/// <summary>
/// Per-action options (plan/11 § Action types). The focus options are applied by the context-panel service, not the
/// runner: <c>"Focus": "Profile"</c> brings the profile's window forward first; <c>RestoreFocus</c> gives focus back.
/// </summary>
public sealed record ActionOptions(int DelayMs, bool UseScanCodes, int CharDelayMs, int OpenDelayMs, string OpenKey, string SubmitKey,
    bool FocusProfile = false, bool RestoreFocus = false, int FocusSettleMs = 150)
{
    public static readonly ActionOptions Default = new(0, false, 10, 80, "Enter", "Enter");

    public static ActionOptions From(JsonElement e)
    {
        int Int(string name, int fallback, int max) =>
            e.TryGetProperty(name, out var v) && v.TryGetInt32(out var i) ? Math.Clamp(i, 0, max) : fallback;
        string Str(string name, string fallback) =>
            e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : fallback;
        bool Flag(string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
        return new ActionOptions(
            Int("DelayMs", 0, 2000),
            Flag("UseScanCodes"),
            Int("CharDelayMs", 10, 500),
            Int("OpenDelayMs", 80, 2000),
            Str("OpenKey", "Enter"),
            Str("SubmitKey", "Enter"),
            Str("Focus", "").Equals("Profile", StringComparison.OrdinalIgnoreCase),
            Flag("RestoreFocus"),
            Int("FocusSettleMs", 150, 2000));
    }
}

/// <summary>A key chord such as Ctrl+Shift+M, as virtual-key codes (modifiers first).</summary>
public sealed record KeyChord(IReadOnlyList<ushort> Modifiers, ushort Key)
{
    private const ushort VK_SHIFT = 0x10, VK_CONTROL = 0x11, VK_MENU = 0x12, VK_LWIN = 0x5B;

    public static KeyChord? Parse(string text)
    {
        var mods = new List<ushort>();
        ushort? key = null;
        foreach (var raw in text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            switch (raw.ToLowerInvariant())
            {
                case "ctrl" or "control": mods.Add(VK_CONTROL); break;
                case "alt": mods.Add(VK_MENU); break;
                case "shift": mods.Add(VK_SHIFT); break;
                case "win" or "windows": mods.Add(VK_LWIN); break;
                default:
                    if (key is not null) return null;
                    var name = raw.Length == 1 && char.IsDigit(raw[0]) ? "D" + raw : raw;
                    if (raw.Equals("Enter", StringComparison.OrdinalIgnoreCase)) name = "Return";
                    if (raw.Equals("Esc", StringComparison.OrdinalIgnoreCase)) name = "Escape";
                    if (!Enum.TryParse<Keys>(name, ignoreCase: true, out var k) || k is Keys.None || (int)k > 0xFE) return null;
                    key = (ushort)k;
                    break;
            }
        }
        return key is { } found ? new KeyChord(mods.Distinct().ToList(), found) : null;
    }

    /// <summary>"4, V, Ctrl+S" → three chords; null if any part can't be read.</summary>
    public static IReadOnlyList<KeyChord>? ParseSequence(string text)
    {
        var chords = new List<KeyChord>();
        foreach (var part in text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (Parse(part) is not { } chord) return null;
            chords.Add(chord);
        }
        return chords.Count > 0 ? chords : null;
    }
}
