using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using DeskDashboard.Contracts;
using DeskDashboard.KvmAgent.Actions;

namespace DeskDashboard.KvmAgent.Panels;

public enum MatchMode
{
    /// <summary>Active only while the app's window is focused (games, editors).</summary>
    Foreground,

    /// <summary>Active while a matching window exists anywhere (Zoom: keep Mute while you're in another app).</summary>
    WindowExists,
}

/// <summary>When a profile is active (plan/11-context-panels.md § Match rules).</summary>
public sealed record PanelMatch
{
    /// <summary>The window's exe name, e.g. "Zoom.exe" (case-insensitive). Required.</summary>
    public string Process { get; init; } = "";

    /// <summary>An optional regex on the window title.</summary>
    public string? WindowTitle { get; init; }

    public MatchMode Mode { get; init; } = MatchMode.Foreground;

    /// <summary>Only while the app is using the microphone (Teams, Slack huddles: "you're in a call").</summary>
    public bool MicInUse { get; init; }
}

/// <summary>One button in panels.json. The action stays on the PC; the Pi sees only id, label and icon.</summary>
public sealed record PanelButton
{
    public string Id { get; init; } = "";
    public string Label { get; init; } = "";

    /// <summary>A built-in icon name ("mic-off"), an emoji, or a PNG file (absolute, or relative to the config folder).</summary>
    public string? Icon { get; init; }

    public JsonObject? Action { get; init; }
    public bool Confirm { get; init; }
    public bool Toggle { get; init; }
    public PanelButtonStyle Style { get; init; }
}

public sealed record PanelGroup
{
    public string Name { get; init; } = "";
    public List<PanelButton> Buttons { get; init; } = [];
}

/// <summary>One profile of panels.json (plan/11 § Profile definition): a flat <see cref="Buttons"/> list or <see cref="Groups"/>.</summary>
public sealed record PanelProfile
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public PanelMatch Match { get; init; } = new();
    public int Priority { get; init; } = 50;

    /// <summary>Keys, Text and Chat go as hardware scan codes (many games ignore virtual keys and Unicode).</summary>
    public bool Game { get; init; }

    /// <summary>One line in the panel's header, e.g. "Cheats disable achievements".</summary>
    public string? HeaderNote { get; init; }

    /// <summary>A quieter header line, e.g. "Camera, hand and blur briefly focus Teams".</summary>
    public string? Hint { get; init; }

    public bool NotifyWhenNotSelected { get; init; }
    public List<PanelButton>? Buttons { get; init; }
    public List<PanelGroup>? Groups { get; init; }

    [JsonIgnore]
    public IReadOnlyList<PanelGroup> AllGroups =>
        Groups is { Count: > 0 } g ? g : [new PanelGroup { Name = "", Buttons = Buttons ?? [] }];
}

public sealed record PanelFile
{
    public List<PanelProfile> Profiles { get; init; } = [];
}

/// <summary>A profile ready to match and run: its title regex compiled and its actions parsed.</summary>
public sealed class CompiledProfile
{
    private readonly Dictionary<string, (PanelButton Button, AgentAction Action)> _buttons;

    private CompiledProfile(PanelProfile profile, Regex? title, Dictionary<string, (PanelButton, AgentAction)> buttons)
    {
        Profile = profile;
        Title = title;
        _buttons = buttons;
    }

    public PanelProfile Profile { get; }
    public string Id => Profile.Id;
    public Regex? Title { get; }

    public (PanelButton Button, AgentAction Action)? Find(string buttonId) =>
        _buttons.TryGetValue(buttonId, out var b) ? b : null;

    /// <summary>Checks and compiles a profile; returns why it can't be used otherwise.</summary>
    public static (CompiledProfile? Profile, string? Error) Compile(PanelProfile p)
    {
        if (!IdRegex.IsMatch(p.Id)) return (null, $"Profile id '{p.Id}' must be 1–64 letters, digits, - or _.");
        if (string.IsNullOrWhiteSpace(p.Name)) return (null, $"Profile '{p.Id}' needs a name.");
        if (string.IsNullOrWhiteSpace(p.Match.Process)) return (null, $"Profile '{p.Id}' needs Match.Process (an exe name such as Zoom.exe).");
        Regex? title = null;
        if (!string.IsNullOrEmpty(p.Match.WindowTitle))
        {
            try { title = new Regex(p.Match.WindowTitle, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50)); }
            catch (ArgumentException ex) { return (null, $"Profile '{p.Id}': WindowTitle isn't a valid regex ({ex.Message})."); }
        }
        if (p.Buttons is { Count: > 0 } && p.Groups is { Count: > 0 }) return (null, $"Profile '{p.Id}' has both Buttons and Groups; use one.");
        var buttons = new Dictionary<string, (PanelButton, AgentAction)>(StringComparer.OrdinalIgnoreCase);
        foreach (var g in p.AllGroups)
        {
            foreach (var b in g.Buttons)
            {
                if (!IdRegex.IsMatch(b.Id)) return (null, $"Profile '{p.Id}': button id '{b.Id}' must be 1–64 letters, digits, - or _.");
                if (b.Action is null) return (null, $"Profile '{p.Id}': button '{b.Id}' has no Action.");
                var (action, error) = AgentAction.Parse(JsonSerializer.SerializeToElement(b.Action));
                if (action is null) return (null, $"Profile '{p.Id}': button '{b.Id}': {error}");
                if (!buttons.TryAdd(b.Id, (b, action))) return (null, $"Profile '{p.Id}': duplicate button id '{b.Id}'.");
            }
        }
        return (new CompiledProfile(p, title, buttons), null);
    }

    /// <summary>What the Pi gets: labels and icons only. <paramref name="icon"/> turns a PNG path into "png:hash".</summary>
    public PanelProfileDto ToDto(Func<string?, string?> icon) => new(
        Profile.Id,
        Profile.Name,
        Profile.AllGroups.Select(g => new PanelGroupDto(g.Name,
            g.Buttons.Select(b => new PanelButtonDto(b.Id, b.Label, icon(b.Icon), b.Confirm, b.Toggle, b.Style)).ToList())).ToList(),
        Profile.HeaderNote,
        Profile.Hint,
        Profile.NotifyWhenNotSelected);

    internal static readonly Regex IdRegex = new("^[A-Za-z0-9][A-Za-z0-9_-]{0,63}$", RegexOptions.Compiled);
}

/// <summary>Custom PNG icons for panel buttons: read from disk, hashed like launcher icons, sent to the Pi once.</summary>
public sealed class PanelIcons(string configDirectory)
{
    private readonly Dictionary<string, (DateTime Written, IconDto? Icon)> _cache = new(StringComparer.OrdinalIgnoreCase);

    public static bool IsFile(string? icon) =>
        icon is not null && icon.EndsWith(".png", StringComparison.OrdinalIgnoreCase);

    /// <summary>The PNG for a file icon ("custom:minerals.png", "icons\x.png" or an absolute path), or null.</summary>
    public IconDto? Load(string icon)
    {
        var path = Resolve(icon);
        try
        {
            var written = File.GetLastWriteTimeUtc(path);
            if (_cache.TryGetValue(path, out var c) && c.Written == written) return c.Icon;
            var bytes = File.ReadAllBytes(path);
            var hash = Convert.ToHexStringLower(SHA256.HashData(bytes))[..16];
            var dto = new IconDto(hash, bytes);
            _cache[path] = (written, dto.Validate() is null ? dto : null);
            return _cache[path].Icon;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public string Resolve(string icon)
    {
        var name = icon.StartsWith("custom:", StringComparison.OrdinalIgnoreCase) ? icon["custom:".Length..] : icon;
        name = Environment.ExpandEnvironmentVariables(name);
        return Path.IsPathRooted(name) ? name : Path.Combine(configDirectory, name);
    }

    /// <summary>The icon as the Pi sees it: "png:hash" for a readable PNG, nothing for a missing one, else unchanged.</summary>
    public string? ForPi(string? icon) =>
        !IsFile(icon) ? icon : Load(icon!) is { } png ? PanelProfileDto.PngIconPrefix + png.Hash : null;
}
