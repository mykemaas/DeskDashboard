using System.Globalization;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using DeskDashboard.Contracts;
using DeskDashboard.Core.Kvm;
using DeskDashboard.Core.PcControl;
using DeskDashboard.Core.UI;
using Microsoft.Extensions.Options;

namespace DeskDashboard.Core.ContextPanels;

/// <summary>Where the context layer is (plan/design/02-components.md § Context panel, state diagram).</summary>
public enum ContextPanelMode { Hidden, Shown, Minimised }

public enum PanelTileBadge { None, Ok, Fail }

/// <summary>One button on the panel: icon, label, toggle badge, style, the armed (confirm) state and the ✓ / ⚠ badge.</summary>
public sealed partial class ContextPanelTile : ObservableObject
{
    private static readonly Dictionary<string, string> Aliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["screen"] = "share", ["people"] = "users", ["camera"] = "video",
    };

    public ContextPanelTile(PanelButtonDto button, Func<string, string?> iconPath)
    {
        Button = button;
        // "Leave" → "Tap again to leave"; an acronym such as "UNN news" keeps its case.
        var label = button.Label.Length > 1 && !char.IsUpper(button.Label[1])
            ? char.ToLower(button.Label[0], CultureInfo.InvariantCulture) + button.Label[1..]
            : button.Label;
        ArmedText = "Tap again to " + label;
        var icon = button.Icon?.Trim();
        if (string.IsNullOrEmpty(icon)) return;
        if (icon.StartsWith(PanelProfileDto.PngIconPrefix, StringComparison.Ordinal))
        {
            if (iconPath(icon[PanelProfileDto.PngIconPrefix.Length..]) is { } path)
            {
                try { IconBitmap = new Bitmap(path); }
                catch (Exception ex) when (ex is IOException or ArgumentException or InvalidOperationException) { }
            }
        }
        else if (icon.All(c => char.IsAsciiLetterOrDigit(c) || c == '-'))
        {
            var name = Aliases.GetValueOrDefault(icon, icon);
            IconKey = "Icon" + string.Concat(name.Split('-', StringSplitOptions.RemoveEmptyEntries)
                .Select(p => char.ToUpperInvariant(p[0]) + p[1..]));
        }
        else
        {
            IconText = icon; // an emoji or a short symbol
        }
    }

    public PanelButtonDto Button { get; }
    public string Id => Button.Id;
    public string Label => Button.Label;

    /// <summary>A resource key such as "IconMicOff", resolved by the view (an unknown key shows no icon).</summary>
    public string? IconKey { get; }

    public Bitmap? IconBitmap { get; }
    public string? IconText { get; }
    public bool HasBitmap => IconBitmap is not null;
    public bool HasText => IconText is not null;
    public bool Toggle => Button.Toggle;
    public bool IsDanger => Button.Style == PanelButtonStyle.Danger;
    public bool IsPositive => Button.Style == PanelButtonStyle.Positive;

    /// <summary>"Tap again to leave": shown while a Confirm button is armed (2 s).</summary>
    public string ArmedText { get; }

    [ObservableProperty] public partial bool Armed { get; set; }
    [ObservableProperty] public partial PanelTileBadge Badge { get; set; }

    public bool IsOk => Badge == PanelTileBadge.Ok;
    public bool IsFail => Badge == PanelTileBadge.Fail;

    partial void OnBadgeChanged(PanelTileBadge value)
    {
        OnPropertyChanged(nameof(IsOk));
        OnPropertyChanged(nameof(IsFail));
    }
}

/// <summary>A group tab in the header.</summary>
public sealed partial class ContextPanelTab(string name, int index) : ObservableObject
{
    public string Name { get; } = name;
    public int Index { get; } = index;
    [ObservableProperty] public partial bool Selected { get; set; }
}

/// <summary>
/// The context layer (plan/11-context-panels.md § Panel UI; design/02 § Context panel): shows the selected PC's active
/// profile. Hidden → Shown when the selected PC reports a profile (or the KVM switches to a PC that has one);
/// ◀ minimises to the edge tab; a swipe right dismisses it until the profile ends; the profile ending, or the KVM
/// switching to a PC without one, hides it. Tabs for groups (remembered per profile), up to <see cref="PageSize"/>
/// tiles per page, two taps for Confirm buttons, and the PC's own ✓ / ⚠ answer on each tile. A panel arriving closes
/// any overlay.
/// </summary>
public sealed partial class ContextPanelViewModel : ObservableObject, IDisposable
{
    public const int PageSize = 10;
    public static readonly TimeSpan ConfirmWindow = TimeSpan.FromSeconds(2);
    public static readonly TimeSpan BadgeTime = TimeSpan.FromSeconds(1.5);

    private readonly ContextPanelState _state;
    private readonly IKvmState _kvm;
    private readonly IPcControl _pc;
    private readonly IOverlayService? _overlay;
    private readonly IOptionsMonitor<ContextPanelOptions>? _options;
    private readonly TimeProvider _time;
    private readonly ITimer _disarm;
    private readonly IDisposable? _optionsSub;
    private readonly Dictionary<string, int> _tabByProfile = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _dismissed = new(StringComparer.OrdinalIgnoreCase);
    private string? _key;
    private PanelProfileDto? _profile;

    public ContextPanelViewModel(ContextPanelState state, IKvmState kvm, IPcControl pc, IOverlayService? overlay = null,
        IOptionsMonitor<ContextPanelOptions>? options = null, TimeProvider? time = null)
    {
        _state = state;
        _kvm = kvm;
        _pc = pc;
        _overlay = overlay;
        _options = options;
        _time = time ?? TimeProvider.System;
        _disarm = _time.CreateTimer(_ => OnUi(Disarm), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _state.Changed += OnSourceChanged;
        _kvm.Changed += OnKvmChanged;
        _optionsSub = _options?.OnChange((_, _) => OnUi(Refresh));
        Refresh();
    }

    private ContextPanelOptions Options => _options?.CurrentValue ?? new ContextPanelOptions();

    [ObservableProperty] public partial ContextPanelMode Mode { get; private set; }
    [ObservableProperty] public partial string Name { get; private set; } = "";
    [ObservableProperty] public partial string MachineName { get; private set; } = "";
    [ObservableProperty] public partial bool HomeAccent { get; private set; } = true;
    [ObservableProperty] public partial string? HeaderNote { get; private set; }
    [ObservableProperty] public partial string? Hint { get; private set; }
    [ObservableProperty] public partial IReadOnlyList<ContextPanelTab> Tabs { get; private set; } = [];
    [ObservableProperty] public partial IReadOnlyList<ContextPanelTile> Tiles { get; private set; } = [];
    [ObservableProperty] public partial int PageIndex { get; private set; }
    [ObservableProperty] public partial int PageCount { get; private set; } = 1;
    [ObservableProperty] public partial ContextPanelWidth Width { get; private set; }

    public bool IsShown => Mode == ContextPanelMode.Shown;
    public bool IsMinimised => Mode == ContextPanelMode.Minimised;
    public bool HasTabs => Tabs.Count > 1;
    public bool HasPages => PageCount > 1;
    public string PageText => $"{PageIndex + 1}/{PageCount}";

    /// <summary>The profile on screen (shown or minimised), for tests and the admin preview.</summary>
    public string? ProfileId => _profile?.Id;

    /// <summary>The PC the panel is about.</summary>
    public string? MachineId { get; private set; }

    partial void OnModeChanged(ContextPanelMode value)
    {
        OnPropertyChanged(nameof(IsShown));
        OnPropertyChanged(nameof(IsMinimised));
    }

    partial void OnTabsChanged(IReadOnlyList<ContextPanelTab> value) => OnPropertyChanged(nameof(HasTabs));

    partial void OnPageCountChanged(int value)
    {
        OnPropertyChanged(nameof(HasPages));
        OnPropertyChanged(nameof(PageText));
    }

    partial void OnPageIndexChanged(int value) => OnPropertyChanged(nameof(PageText));

    // ---- Following the selected PC -----------------------------------------------------------------------

    private string? SelectedMachine
    {
        get
        {
            var s = _kvm.Current;
            return s.Confidence is SelectionConfidence.Confirmed or SelectionConfidence.Inferred ? s.SelectedMachineId : null;
        }
    }

    private void OnSourceChanged(object? sender, string machineId) => OnUi(Refresh);

    private void OnKvmChanged(object? sender, KvmStateDto e) => OnUi(Refresh);

    /// <summary>Recomputes what's on screen from the selected PC and its active profile.</summary>
    public void Refresh()
    {
        // A dismissal lasts until that profile ends on that PC.
        foreach (var dismissed in _dismissed.ToList())
        {
            var (machine, profile) = Split(dismissed);
            if (!string.Equals(_state.Get(machine)?.Id, profile, StringComparison.OrdinalIgnoreCase)) _dismissed.Remove(dismissed);
        }

        var options = Options;
        Width = options.Width;
        var machineId = SelectedMachine;
        var active = options.Enabled && machineId is not null ? _state.Get(machineId) : null;
        var key = active is null ? null : Key(machineId!, active.Id);

        if (key is null || _dismissed.Contains(key))
        {
            _key = null;
            _profile = null;
            MachineId = null;
            Mode = ContextPanelMode.Hidden;
            return;
        }

        var arriving = !string.Equals(key, _key, StringComparison.OrdinalIgnoreCase);
        _key = key;
        MachineId = machineId;
        var contentChanged = arriving || !ReferenceEquals(active, _profile);
        _profile = active;
        if (contentChanged) Build(active!, machineId!);
        if (arriving)
        {
            Mode = options.AutoShow ? ContextPanelMode.Shown : ContextPanelMode.Minimised;
            if (Mode == ContextPanelMode.Shown) _overlay?.Close(); // the panel is about what you're doing now
        }
    }

    private void Build(PanelProfileDto profile, string machineId)
    {
        var machine = _kvm.Current.Machines.FirstOrDefault(m => string.Equals(m.Id, machineId, StringComparison.OrdinalIgnoreCase));
        Name = profile.Name;
        MachineName = machine?.DisplayName ?? machineId;
        HomeAccent = !string.Equals(machineId, "work", StringComparison.OrdinalIgnoreCase);
        HeaderNote = profile.HeaderNote;
        Hint = profile.HeaderNote is null ? profile.Hint : null;
        var tab = Math.Clamp(_tabByProfile.GetValueOrDefault(profile.Id), 0, profile.Groups.Count - 1);
        Tabs = profile.Groups.Count > 1 ? [.. profile.Groups.Select((g, i) => new ContextPanelTab(g.Name, i) { Selected = i == tab })] : [];
        ShowGroup(tab, page: 0);
    }

    private int CurrentTab => Tabs.FirstOrDefault(t => t.Selected)?.Index ?? 0;

    private void ShowGroup(int tab, int page)
    {
        if (_profile is null) return;
        var buttons = _profile.Groups[tab].Buttons;
        PageCount = Math.Max(1, (buttons.Count + PageSize - 1) / PageSize);
        PageIndex = Math.Clamp(page, 0, PageCount - 1);
        Tiles = [.. buttons.Skip(PageIndex * PageSize).Take(PageSize).Select(b => new ContextPanelTile(b, h => _pc.IconPath(h)))];
    }

    // ---- Gestures ----------------------------------------------------------------------------------------

    /// <summary>◀ in the header.</summary>
    public void Minimise()
    {
        if (Mode == ContextPanelMode.Shown) Mode = ContextPanelMode.Minimised;
    }

    /// <summary>A tap on the edge tab.</summary>
    public void Restore()
    {
        if (Mode != ContextPanelMode.Minimised) return;
        Mode = ContextPanelMode.Shown;
        _overlay?.Close();
    }

    /// <summary>Swipe right: away until the app is left and re-entered.</summary>
    public void Dismiss()
    {
        if (_key is null) return;
        _dismissed.Add(_key);
        Refresh();
    }

    public void SelectTab(int index)
    {
        if (_profile is null || index < 0 || index >= _profile.Groups.Count) return;
        foreach (var t in Tabs) t.Selected = t.Index == index;
        _tabByProfile[_profile.Id] = index;
        ShowGroup(index, page: 0);
    }

    /// <summary>Swipe left/right inside the panel: the next or previous page. False at the ends.</summary>
    public bool TurnPage(int by)
    {
        var next = PageIndex + by;
        if (next < 0 || next >= PageCount) return false;
        ShowGroup(CurrentTab, next);
        return true;
    }

    /// <summary>
    /// A tile tap: a Confirm button arms on the first tap (2 s), and sends on the second; others send at once. The
    /// tile shows ✓ or ⚠ from the PC's own answer for 1.5 s.
    /// </summary>
    public async Task TapAsync(ContextPanelTile tile)
    {
        if (_profile is null || MachineId is null) return;
        if (tile.Button.Confirm && !tile.Armed)
        {
            Disarm();
            tile.Armed = true;
            _disarm.Change(ConfirmWindow, Timeout.InfiniteTimeSpan);
            return;
        }
        tile.Armed = false;
        CommandResult result;
        try { result = await _pc.InvokeButtonAsync(MachineId, _profile.Id, tile.Id); }
        catch (Exception ex) { result = new CommandResult(CommandOutcome.Failed, ex.Message); }
        LastResult = result;
        tile.Badge = result.Ok ? PanelTileBadge.Ok : PanelTileBadge.Fail;
        _ = ClearBadgeLater(tile);
    }

    /// <summary>The last button's answer (the ⚠ reason, for tests and the log).</summary>
    public CommandResult? LastResult { get; private set; }

    private async Task ClearBadgeLater(ContextPanelTile tile)
    {
        try { await Task.Delay(BadgeTime, _time); }
        catch (OperationCanceledException) { return; }
        OnUi(() => tile.Badge = PanelTileBadge.None);
    }

    private void Disarm()
    {
        foreach (var t in Tiles) t.Armed = false;
    }

    private static string Key(string machine, string profile) => machine + "\u001f" + profile;

    private static (string Machine, string Profile) Split(string key)
    {
        var i = key.IndexOf('\u001f');
        return (key[..i], key[(i + 1)..]);
    }

    private static void OnUi(Action a)
    {
        if (Dispatcher.UIThread.CheckAccess()) a();
        else Dispatcher.UIThread.Post(a);
    }

    public void Dispose()
    {
        _state.Changed -= OnSourceChanged;
        _kvm.Changed -= OnKvmChanged;
        _optionsSub?.Dispose();
        _disarm.Dispose();
    }
}
