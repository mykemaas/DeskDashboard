using Avalonia;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DeskDashboard.Contracts;
using DeskDashboard.Core.Kvm;
using DeskDashboard.Core.PcControl;
using DeskDashboard.Core.UI;
using DeskDashboard.Core.Widgets;

namespace DeskDashboard.Widgets.PcControls;

/// <summary>plan/04-widgets.md § PC Controls: options.</summary>
public sealed class PcControlsOptions
{
    /// <summary>"selected" (follows the KVM), or a machine id to always control that PC.</summary>
    public string Target { get; set; } = "selected";

    public int MaxLaunchers { get; set; } = 8;
    public bool ShowVolume { get; set; } = true;
}

public enum TileBadge { None, Ok, Fail }

/// <summary>One launcher tile: the PC's icon (or a monogram until it arrives) and the ✓ / ⚠ corner badge.</summary>
public sealed partial class LauncherTile(string id, string name, Bitmap? icon) : ObservableObject
{
    public string Id { get; } = id;
    public string Name { get; } = name;
    public Bitmap? Icon { get; } = icon;
    public bool HasIcon => Icon is not null;
    public string Monogram { get; } = string.IsNullOrWhiteSpace(name) ? "?" : name.Trim()[..1].ToUpperInvariant();

    [ObservableProperty]
    public partial TileBadge Badge { get; set; }

    public bool IsOk => Badge == TileBadge.Ok;
    public bool IsFail => Badge == TileBadge.Fail;

    partial void OnBadgeChanged(TileBadge value)
    {
        OnPropertyChanged(nameof(IsOk));
        OnPropertyChanged(nameof(IsFail));
    }
}

/// <summary>
/// Controls for the PC that has the KVM (plan/04-widgets.md § PC Controls; mockup 04-pc-controls): a header with the
/// PC's name in its accent, the volume row (mute, −, slider, +, value), and that PC's own launchers with "More". When
/// the KVM switches, the controls switch with it. Long-press the name to control the other PC without switching (until
/// the KVM switches or 30 s pass without a command; tap the name to return). An asleep or offline PC dims the controls
/// (never hides them) and says why. Volume changes are optimistic; the PC's pushes take over once the finger is off.
/// </summary>
public sealed partial class PcControlsWidgetViewModel : WidgetViewModel
{
    public const double HeaderHeight = 52;
    public const int Step = 5;
    public static readonly TimeSpan SendInterval = TimeSpan.FromMilliseconds(100);
    public static readonly TimeSpan BadgeTime = TimeSpan.FromSeconds(1.5);
    public static readonly TimeSpan OverrideTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan LocalHold = TimeSpan.FromMilliseconds(800);
    private static readonly Dictionary<string, Bitmap?> IconCache = [];

    private readonly PcControlsOptions _options;
    private readonly IPcControl _pc;
    private readonly IKvmState _kvm;
    private readonly IOverlayService? _overlay;
    private readonly TimeProvider _time;
    private readonly ITimer _sendTimer;
    private readonly ITimer _overrideTimer;
    private string? _override;
    private string? _lastSelected;
    private int? _pendingVolume;
    private DateTimeOffset _lastSend = DateTimeOffset.MinValue;
    private DateTimeOffset _localUntil = DateTimeOffset.MinValue;
    private IReadOnlyList<LauncherDto> _launchers = [];

    public PcControlsWidgetViewModel(PcControlsOptions options, IPcControl pc, IKvmState kvm, IOverlayService? overlay = null, TimeProvider? time = null)
    {
        _options = options;
        _pc = pc;
        _kvm = kvm;
        _overlay = overlay;
        _time = time ?? TimeProvider.System;
        _sendTimer = _time.CreateTimer(_ => FlushVolume(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _overrideTimer = _time.CreateTimer(_ => OnUi(() => { _override = null; Refresh(); }), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _lastSelected = kvm.Current.SelectedMachineId;
        _pc.Changed += OnPcChanged;
        _kvm.Changed += OnKvmChanged;
        Refresh();
    }

    [ObservableProperty] public partial string MachineName { get; private set; } = "";
    [ObservableProperty] public partial bool HomeAccent { get; private set; } = true;
    [ObservableProperty] public partial string Subtitle { get; private set; } = "";
    [ObservableProperty] public partial bool IsTargetingOther { get; private set; }
    [ObservableProperty] public partial bool Available { get; private set; }
    [ObservableProperty] public partial bool VolumeKnown { get; private set; }
    [ObservableProperty] public partial string? Reason { get; private set; }
    [ObservableProperty] public partial int Volume { get; private set; }

    /// <summary>The number, or "–" while the PC's volume isn't known (asleep, offline, an old agent).</summary>
    public string VolumeText => VolumeKnown ? Volume.ToString(System.Globalization.CultureInfo.InvariantCulture) : "–";

    partial void OnVolumeChanged(int value) => OnPropertyChanged(nameof(VolumeText));
    [ObservableProperty] public partial bool Muted { get; private set; }
    [ObservableProperty] public partial IReadOnlyList<LauncherTile> Tiles { get; private set; } = [];
    [ObservableProperty] public partial bool HasMore { get; private set; }

    /// <summary>Shown where the tiles go when an online PC has no launchers yet.</summary>
    [ObservableProperty] public partial string? EmptyHint { get; private set; }

    public bool ShowVolume => _options.ShowVolume;
    public bool VolumeEnabled => Available && VolumeKnown;

    /// <summary>How many 120 px tiles fit, set by the view from its width.</summary>
    public int TileCapacity
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            BuildTiles();
        }
    } = 5;

    /// <summary>The PC the controls act on: a fixed option, the long-press override, the selected PC, or the last known one.</summary>
    public string? Target =>
        !string.Equals(_options.Target, "selected", StringComparison.OrdinalIgnoreCase) ? _options.Target :
        _override ?? _pc.DefaultTarget ?? _kvm.Current.SelectedMachineId;

    partial void OnAvailableChanged(bool value) => OnPropertyChanged(nameof(VolumeEnabled));
    partial void OnVolumeKnownChanged(bool value)
    {
        OnPropertyChanged(nameof(VolumeEnabled));
        OnPropertyChanged(nameof(VolumeText));
    }

    // ---- Gestures ---------------------------------------------------------------------------------------------

    /// <summary>Long-press on the header: control the other PC without switching the KVM.</summary>
    public override void OnLongPress(Point position)
    {
        if (position.Y > HeaderHeight || !string.Equals(_options.Target, "selected", StringComparison.OrdinalIgnoreCase)) return;
        var others = _kvm.Current.Machines.Where(m => !string.Equals(m.Id, Target, StringComparison.OrdinalIgnoreCase)).ToList();
        if (others.Count != 1) return;
        _override = string.Equals(others[0].Id, _pc.DefaultTarget, StringComparison.OrdinalIgnoreCase) ? null : others[0].Id;
        RestartOverrideTimer();
        Refresh();
    }

    /// <summary>A tap on the header while controlling the other PC returns to the selected one.</summary>
    public override void OnTap(Point position)
    {
        if (position.Y > HeaderHeight || _override is null) return;
        _override = null;
        Refresh();
    }

    // ---- Volume -----------------------------------------------------------------------------------------------

    [RelayCommand]
    private Task ToggleMute()
    {
        Muted = !Muted;
        HoldLocal();
        return Run(_pc.ToggleMuteAsync(Target));
    }

    [RelayCommand]
    private Task StepDown() => StepBy(-Step);

    [RelayCommand]
    private Task StepUp() => StepBy(Step);

    private Task StepBy(int delta)
    {
        Volume = Math.Clamp(Volume + delta, 0, 100);
        HoldLocal();
        return Run(_pc.StepVolumeAsync(Target, delta));
    }

    /// <summary>The slider: at most one command per <see cref="SendInterval"/> while dragging, and the final value on release.</summary>
    public void OnSliderDragged(int value, bool final)
    {
        Volume = value;
        HoldLocal();
        _pendingVolume = value;
        var wait = _lastSend + SendInterval - _time.GetUtcNow();
        if (final || wait <= TimeSpan.Zero) FlushVolume();
        else _sendTimer.Change(wait, Timeout.InfiniteTimeSpan);
    }

    private void FlushVolume()
    {
        if (_pendingVolume is not { } v) return;
        _pendingVolume = null;
        _lastSend = _time.GetUtcNow();
        _ = Run(_pc.SetVolumeAsync(Target, v));
    }

    /// <summary>Our own change wins over the PC's echoes for a moment, so the slider doesn't jump back mid-drag.</summary>
    private void HoldLocal()
    {
        _localUntil = _time.GetUtcNow() + LocalHold;
        RestartOverrideTimer();
    }

    private async Task Run(Task<CommandResult> command)
    {
        var r = await command;
        if (!r.Ok) OnUi(Refresh); // put the PC's real state back
    }

    // ---- Launchers --------------------------------------------------------------------------------------------

    [RelayCommand]
    private async Task Launch(LauncherTile tile)
    {
        RestartOverrideTimer();
        var r = await _pc.LaunchAsync(Target, tile.Id);
        OnUi(() => tile.Badge = r.Ok ? TileBadge.Ok : TileBadge.Fail);
        await Task.Delay(BadgeTime, _time);
        OnUi(() => tile.Badge = TileBadge.None);
    }

    [RelayCommand]
    private void OpenMore() =>
        _overlay?.Show(new MoreLaunchersViewModel(MachineName, HomeAccent, AllTiles(), this));

    internal async Task LaunchFromMoreAsync(LauncherTile tile)
    {
        _overlay?.Close(); // launching an app closes the overlay (design/03)
        await LaunchCommand.ExecuteAsync(tile);
    }

    private List<LauncherTile> AllTiles() => _launchers.Select(MakeTile).ToList();

    private LauncherTile MakeTile(LauncherDto l) => new(l.Id, l.Name, LoadIcon(l.IconHash));

    private Bitmap? LoadIcon(string? hash)
    {
        if (hash is null) return null;
        lock (IconCache)
        {
            if (IconCache.TryGetValue(hash, out var cached) && cached is not null) return cached;
            var path = _pc.IconPath(hash);
            Bitmap? bitmap = null;
            if (path is not null)
            {
                try { bitmap = new Bitmap(path); }
                catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException) { }
            }
            IconCache[hash] = bitmap;
            return bitmap;
        }
    }

    private void BuildTiles()
    {
        var onPanel = _launchers.Where(l => l.OnPanel).Take(Math.Max(0, _options.MaxLaunchers)).ToList();
        var capacity = Math.Max(1, TileCapacity);
        var fitsAll = onPanel.Count <= capacity && onPanel.Count == _launchers.Count;
        var shown = fitsAll ? onPanel : onPanel.Take(capacity - 1).ToList();
        HasMore = !fitsAll && _launchers.Count > 0;
        // Keep tiles (and their badges) whose launcher didn't change.
        var old = Tiles.ToDictionary(t => t.Id, StringComparer.OrdinalIgnoreCase);
        Tiles = shown.Select(l => old.TryGetValue(l.Id, out var t) && t.Name == l.Name && (t.Icon is not null || l.IconHash is null) ? t : MakeTile(l)).ToList();
    }

    // ---- State ------------------------------------------------------------------------------------------------

    private void OnPcChanged(object? sender, string machineId)
    {
        if (string.Equals(machineId, Target, StringComparison.OrdinalIgnoreCase)) OnUi(Refresh);
    }

    private void OnKvmChanged(object? sender, KvmStateDto s)
    {
        OnUi(() =>
        {
            if (s.SelectedMachineId != _lastSelected && s.Confidence is SelectionConfidence.Confirmed or SelectionConfidence.Inferred)
            {
                _lastSelected = s.SelectedMachineId;
                _override = null; // the KVM switched: follow it
            }
            Refresh();
        });
    }

    private void RestartOverrideTimer()
    {
        if (_override is not null) _overrideTimer.Change(OverrideTimeout, Timeout.InfiniteTimeSpan);
    }

    internal void Refresh()
    {
        var s = _kvm.Current;
        if (s.Machines.Count == 0)
        {
            ErrorTitle = "PC Controls not set up";
            SetError("No PCs are configured. Add them on the admin site's KVM page.");
            return;
        }
        var target = Target;
        var machine = s.Machines.FirstOrDefault(m => string.Equals(m.Id, target, StringComparison.OrdinalIgnoreCase));
        IsTargetingOther = _override is not null;
        if (machine is null)
        {
            MachineName = "NO PC";
            Subtitle = "No PC has the KVM";
            Available = false;
            Reason = "No PC has the KVM right now";
            VolumeKnown = false;
            _launchers = [];
            BuildTiles();
            Status = WidgetStatus.Ok;
            return;
        }

        MachineName = machine.DisplayName.ToUpperInvariant();
        HomeAccent = machine.Port != 2 && !string.Equals(machine.Id, "work", StringComparison.OrdinalIgnoreCase);
        Subtitle = IsTargetingOther
            ? $"Controlling {machine.DisplayName} without switching the KVM · tap the name to return"
            : !string.Equals(_options.Target, "selected", StringComparison.OrdinalIgnoreCase) ? $"Always {machine.DisplayName}"
            : "Selected PC · long-press the name to control the other PC";
        Available = machine.Online;
        Reason = machine.Online ? null
            : $"{machine.DisplayName} is {(machine.Power == MachinePowerState.Asleep ? "asleep" : "offline")} · controls unavailable";

        var snapshot = _pc.Get(machine.Id);
        VolumeKnown = snapshot.Audio is not null;
        if (snapshot.Audio is { } audio && _time.GetUtcNow() >= _localUntil)
        {
            Volume = audio.Volume;
            Muted = audio.Muted;
        }
        else if (snapshot.Audio is null)
        {
            Volume = 0; // don't show another PC's number
            Muted = false;
        }
        _launchers = snapshot.Launchers;
        BuildTiles();
        EmptyHint = machine.Online && _launchers.Count == 0
            ? $"No launchers on {machine.DisplayName} yet: add them from its tray icon → Launchers & Panels…"
            : null;
        ErrorMessage = null;
        Status = WidgetStatus.Ok;
    }

    public override ValueTask DisposeAsync()
    {
        _pc.Changed -= OnPcChanged;
        _kvm.Changed -= OnKvmChanged;
        _sendTimer.Dispose();
        _overrideTimer.Dispose();
        return base.DisposeAsync();
    }
}

/// <summary>"More": every launcher of the target PC in an overlay (design/03: closes on ✕, scrim, launching, 30 s).</summary>
public sealed partial class MoreLaunchersViewModel : WidgetViewModel
{
    private readonly PcControlsWidgetViewModel _owner;

    public MoreLaunchersViewModel(string machineName, bool homeAccent, IReadOnlyList<LauncherTile> tiles, PcControlsWidgetViewModel owner)
    {
        _owner = owner;
        MachineName = machineName;
        HomeAccent = homeAccent;
        Tiles = tiles;
        Status = WidgetStatus.Ok;
    }

    public string MachineName { get; }
    public bool HomeAccent { get; }
    public IReadOnlyList<LauncherTile> Tiles { get; }
    public string Caption => $"All launchers · {Tiles.Count}";

    /// <summary>Wide enough for half the tiles per row (two rows): 118 px tiles, 6 px apart.</summary>
    public double GridWidth => Math.Max(1, (Tiles.Count + 1) / 2) * 124 - 6 + 1;

    [RelayCommand]
    private Task Launch(LauncherTile tile) => _owner.LaunchFromMoreAsync(tile);
}
