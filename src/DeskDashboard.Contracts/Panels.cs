using System.Text.RegularExpressions;

namespace DeskDashboard.Contracts;

/// <summary>How a context-panel button looks (plan/design/02-components.md § Tile).</summary>
public enum PanelButtonStyle
{
    Default,

    /// <summary>Green icon and border: Accept call.</summary>
    Positive,

    /// <summary>Red icon: Leave, Decline, Win now.</summary>
    Danger,
}

/// <summary>
/// One context-panel button as the Pi sees it (plan/11-context-panels.md § Contract additions): an id, a label and an
/// icon, never the action. <see cref="Icon"/> is a built-in icon name (<c>mic-off</c>), <c>png:&lt;hash&gt;</c> for a
/// custom PNG sent with <see cref="IAgentHub.Icon"/>, or a short text such as an emoji.
/// </summary>
public sealed record PanelButtonDto(string Id, string Label, string? Icon, bool Confirm = false, bool Toggle = false,
    PanelButtonStyle Style = PanelButtonStyle.Default);

/// <summary>A tab of buttons. A profile with a flat button list has one group with an empty name.</summary>
public sealed record PanelGroupDto(string Name, IReadOnlyList<PanelButtonDto> Buttons);

/// <summary>The PC's active context profile: what the panel shows (plan/11 § Panel UI on the dashboard).</summary>
public sealed partial record PanelProfileDto(
    string Id,
    string Name,
    IReadOnlyList<PanelGroupDto> Groups,
    string? HeaderNote = null,
    string? Hint = null,
    bool NotifyWhenNotSelected = false)
{
    public const int MaxGroups = 8;
    public const int MaxButtons = 64;
    public const string PngIconPrefix = "png:";

    public IEnumerable<PanelButtonDto> AllButtons => Groups.SelectMany(g => g.Buttons);

    public PanelButtonDto? FindButton(string id) =>
        AllButtons.FirstOrDefault(b => string.Equals(b.Id, id, StringComparison.OrdinalIgnoreCase));

    public string? Validate()
    {
        if (!IdRegex().IsMatch(Id)) return "A profile id is 1–64 letters, digits, - or _.";
        if (string.IsNullOrWhiteSpace(Name) || Name.Length > 64) return $"Profile '{Id}' needs a name of at most 64 characters.";
        if (Groups.Count is 0 or > MaxGroups) return $"Profile '{Id}' needs 1–{MaxGroups} groups.";
        if (HeaderNote?.Length > 120 || Hint?.Length > 120) return "Header notes and hints are at most 120 characters.";
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var count = 0;
        foreach (var g in Groups)
        {
            if (g.Name.Length > 32) return "Group names are at most 32 characters.";
            if (Groups.Count > 1 && string.IsNullOrWhiteSpace(g.Name)) return "With more than one group, every group needs a name.";
            if (g.Buttons.Count == 0) return $"Group '{g.Name}' has no buttons.";
            foreach (var b in g.Buttons)
            {
                count++;
                if (!IdRegex().IsMatch(b.Id)) return $"Button id '{b.Id}' must be 1–64 letters, digits, - or _.";
                if (!ids.Add(b.Id)) return $"Duplicate button id '{b.Id}'.";
                if (string.IsNullOrWhiteSpace(b.Label) || b.Label.Length > 40) return $"Button '{b.Id}' needs a label of at most 40 characters.";
                if (b.Icon is { } icon && (icon.Length > 64 ||
                    (icon.StartsWith(PngIconPrefix, StringComparison.Ordinal) && !IconDto.IsHash(icon[PngIconPrefix.Length..]))))
                    return $"Button '{b.Id}' has a bad icon.";
            }
        }
        return count > MaxButtons ? $"At most {MaxButtons} buttons." : null;
    }

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9_-]{0,63}$")]
    private static partial Regex IdRegex();
}

/// <summary>Agent → Pi: the PC's active profile, or <c>null</c> when none matches.</summary>
public sealed record ActiveProfileDto(PanelProfileDto? Profile)
{
    public static readonly ActiveProfileDto None = new((PanelProfileDto?)null);

    public string? Validate() => Profile?.Validate();
}
