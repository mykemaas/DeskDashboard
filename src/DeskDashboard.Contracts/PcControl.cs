using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace DeskDashboard.Contracts;

/// <summary>A PC's default output device (plan/05-kvm-agent.md § Volume and mute). Pushed on connect and on every change.</summary>
public sealed record AudioStateDto(int Volume, bool Muted, string? DeviceName)
{
    public string? Validate() => Volume is < 0 or > 100 ? "Volume must be 0–100." : null;
}

/// <summary>One launcher as the Pi sees it: an id, a name and an icon, never a path (plan/05 § Program launchers).</summary>
public sealed record LauncherDto(string Id, string Name, string? IconHash, bool OnPanel);

/// <summary>A PC's whole launcher list, in panel order. Pushed on connect and whenever launchers.json changes.</summary>
public sealed record LauncherListDto(IReadOnlyList<LauncherDto> Launchers)
{
    public const int MaxLaunchers = 64;

    public string? Validate()
    {
        if (Launchers.Count > MaxLaunchers) return $"At most {MaxLaunchers} launchers.";
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var l in Launchers)
        {
            if (string.IsNullOrWhiteSpace(l.Id) || l.Id.Length > 64) return "Every launcher needs an id of at most 64 characters.";
            if (!ids.Add(l.Id)) return $"Duplicate launcher id '{l.Id}'.";
            if (string.IsNullOrWhiteSpace(l.Name)) return $"Launcher '{l.Id}' has no name.";
            if (l.IconHash is not null && !IconDto.IsHash(l.IconHash)) return $"Launcher '{l.Id}' has a bad icon hash.";
        }
        return null;
    }
}

/// <summary>A launcher icon, sent once per hash (the Pi caches it). PNG, 64–96 px.</summary>
public sealed partial record IconDto(string Hash, byte[] Png)
{
    public const int MaxBytes = 256 * 1024;

    public string? Validate() =>
        !IsHash(Hash) ? "Bad icon hash." :
        Png.Length is 0 or > MaxBytes ? $"Icons must be 1 byte to {MaxBytes / 1024} KB." :
        !IsPng(Png) ? "Icons must be PNG." :
        null;

    /// <summary>16 lowercase hex characters (the first 8 bytes of a SHA-256).</summary>
    public static bool IsHash(string hash) => HashRegex().IsMatch(hash);

    private static bool IsPng(byte[] b) => b.Length > 8 && b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47;

    [GeneratedRegex("^[0-9a-f]{16}$")]
    private static partial Regex HashRegex();
}

public enum CommandOutcome
{
    /// <summary>The PC did it.</summary>
    Ok,

    /// <summary>The PC declined (for example a launcher whose target is missing).</summary>
    Refused,

    /// <summary>No such launcher id on that PC. The Pi never sends paths, so this is the security boundary.</summary>
    NotFound,

    /// <summary>The PC tried and it went wrong.</summary>
    Failed,

    /// <summary>Pi side: the target PC isn't connected. Commands are never queued.</summary>
    Offline,

    /// <summary>Pi side: no answer in time.</summary>
    Timeout,

    /// <summary>Context panels: that profile isn't active on the PC any more (nothing was sent).</summary>
    NotActive,

    /// <summary>Context panels: the profile's window isn't in front, or couldn't be brought there (nothing was typed).</summary>
    NotForeground,
}

/// <summary>The answer to a Pi → PC command; the panel shows ✓ or ⚠ from it.</summary>
public sealed record CommandResult(CommandOutcome Outcome, string? Message = null)
{
    public static readonly CommandResult Done = new(CommandOutcome.Ok);
    [JsonIgnore]
    public bool Ok => Outcome == CommandOutcome.Ok;
}
