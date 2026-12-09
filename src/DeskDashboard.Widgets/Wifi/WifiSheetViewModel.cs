using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DeskDashboard.Core.Network;
using DeskDashboard.Core.UI;
using DeskDashboard.Core.Widgets;

namespace DeskDashboard.Widgets.Wifi;

/// <summary>A network in the Wi-Fi sheet's list.</summary>
public sealed record WifiNetworkItem(WifiNetwork Network)
{
    public string Ssid => Network.Ssid;
    public bool InUse => Network.InUse;
    public bool IsSecured => Network.IsSecured;
    public string Signal => $"{Network.SignalPercent} %";

    public string Detail =>
        Network.InUse ? "Connected" :
        Network.Saved ? "Saved" :
        Network.IsSecured ? "Secured" : "Open";
}

/// <summary>
/// The Wi-Fi sheet (plan/phases/phase-10-wifi-recovery.md): the networks in range, then the on-screen keyboard for a
/// password. Opened from the info sheet's Wi-Fi row, or by tapping the clock while it shows NO WI-FI.
/// A saved or open network is joined straight away; a new secured one asks for its password first, and so does a
/// saved one whose password was refused.
/// </summary>
public sealed partial class WifiSheetViewModel : WidgetViewModel, IOverlaySheetPadding
{
    /// <summary>Thin padding, so the keyboard's keys can be ~49 px high on the 320 px panel.</summary>
    public Avalonia.Thickness SheetPadding { get; } = new(12, 10);

    public enum SheetPage { List, Password, Busy }

    /// <summary>After a successful connect the sheet closes itself after this long.</summary>
    internal static readonly TimeSpan CloseAfterSuccess = TimeSpan.FromSeconds(3);

    private readonly IWifiControl _wifi;
    private readonly IOverlayService? _overlay;
    private readonly WifiMonitor? _monitor;
    private readonly CancellationTokenSource _cts = new();
    private readonly ITimer _close;
    private WifiNetwork? _target;
    private bool _disposed;

    public WifiSheetViewModel(IWifiControl wifi, IOverlayService? overlay = null, WifiMonitor? monitor = null, TimeProvider? time = null)
    {
        _wifi = wifi;
        _overlay = overlay;
        _monitor = monitor;
        _close = (time ?? TimeProvider.System).CreateTimer(_ => OnUi(CloseIfOpen), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        Header = Describe(monitor?.Current);
        Status = WidgetStatus.Ok;
        _ = RefreshAsync();
    }

    public ObservableCollection<WifiNetworkItem> Networks { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsList), nameof(IsPassword), nameof(IsBusy))]
    public partial SheetPage Page { get; private set; } = SheetPage.List;

    public bool IsList => Page == SheetPage.List;
    public bool IsPassword => Page == SheetPage.Password;
    public bool IsBusy => Page == SheetPage.Busy;

    /// <summary>"Connected to Example WiFi" or "Not connected".</summary>
    [ObservableProperty]
    public partial string Header { get; private set; } = "Wi-Fi";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNoNetworks), nameof(ScanLabel))]
    public partial bool IsScanning { get; private set; }

    public bool HasNoNetworks => !IsScanning && Networks.Count == 0;

    public string ScanLabel => IsScanning ? "Scanning…" : "Rescan";

    /// <summary>The last result or error, under the header (list) or the password field.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMessage))]
    public partial string? Message { get; private set; }

    [ObservableProperty]
    public partial bool MessageIsError { get; private set; }

    public bool HasMessage => !string.IsNullOrEmpty(Message);

    [ObservableProperty]
    public partial string BusyText { get; private set; } = "";

    public string TargetSsid => _target?.Ssid ?? "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayPassword), nameof(CanConnect), nameof(PasswordHint))]
    [NotifyCanExecuteChangedFor(nameof(ConnectCommand))]
    public partial string Password { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayPassword))]
    public partial bool ShowPassword { get; private set; }

    /// <summary>The password as typed, or dots.</summary>
    public string DisplayPassword => ShowPassword ? Password : new string('•', Password.Length);

    /// <summary>WPA: 8–63 characters. WEP: 5 or 13 (or hex); just require something.</summary>
    public bool CanConnect => _target?.IsWep == true ? Password.Length > 0 : Password.Length is >= 8 and <= 63;

    public string PasswordHint => Password.Length == 0
        ? "Type the Wi-Fi password"
        : CanConnect ? "" : "At least 8 characters";

    [RelayCommand]
    private Task Rescan() => RefreshAsync();

    [RelayCommand]
    private async Task Choose(WifiNetworkItem? item)
    {
        if (item is null || IsBusy) return;
        _target = item.Network;
        OnPropertyChanged(nameof(TargetSsid));
        if (item.InUse)
        {
            Show($"Already connected to {item.Ssid}.", error: false);
            return;
        }
        if (item.Network.Saved || !item.IsSecured)
        {
            await ConnectAsync(null);
            return;
        }
        AskPassword(null);
    }

    [RelayCommand]
    private void Back()
    {
        Password = "";
        ShowPassword = false;
        Message = null;
        Page = SheetPage.List;
    }

    [RelayCommand]
    private void ToggleShowPassword() => ShowPassword = !ShowPassword;

    [RelayCommand(CanExecute = nameof(CanConnect))]
    private Task Connect() => ConnectAsync(Password);

    private void AskPassword(string? error)
    {
        Password = "";
        ShowPassword = false;
        if (error is null) Message = null;
        else Show(error, error: true);
        Page = SheetPage.Password;
    }

    private async Task ConnectAsync(string? password)
    {
        if (_target is not { } target) return;
        var previous = Page;
        Message = null;
        BusyText = $"Connecting to {target.Ssid}…";
        Page = SheetPage.Busy;
        WifiConnectResult result;
        try
        {
            result = await _wifi.ConnectAsync(target.Ssid, password, _cts.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            result = new WifiConnectResult(false, ex.Message);
        }
        if (_disposed) return;

        if (result.Ok)
        {
            Password = "";
            ShowPassword = false;
            Page = SheetPage.List;
            Show($"Connected to {target.Ssid}.", error: false);
            Header = $"Connected to {target.Ssid}";
            if (_monitor is not null) _ = _monitor.CheckAsync(_cts.Token);
            _close.Change(CloseAfterSuccess, Timeout.InfiniteTimeSpan);
            await RefreshAsync(rescan: false);
            return;
        }
        if (result.NeedsPassword)
        {
            // A saved profile without a working password (changed on the router, or never stored).
            AskPassword(target.Saved ? "The saved password didn't work. Type the current one." : null);
            return;
        }
        if (password is not null || previous == SheetPage.Password)
        {
            AskPassword(result.Error ?? "Couldn't connect.");
            return;
        }
        Page = SheetPage.List;
        Show(result.Error ?? "Couldn't connect.", error: true);
    }

    private async Task RefreshAsync(bool rescan = true)
    {
        if (IsScanning) return;
        IsScanning = true;
        try
        {
            var status = await _wifi.GetStatusAsync(_cts.Token);
            if (_disposed) return;
            Header = Describe(status);
            if (rescan || Networks.Count == 0)
            {
                var networks = await _wifi.ScanAsync(_cts.Token);
                if (_disposed) return;
                Networks.Clear();
                foreach (var n in networks) Networks.Add(new WifiNetworkItem(n));
            }
            else
            {
                // After a connect: just move the "Connected" mark.
                var items = Networks.Select(i => i with { Network = i.Network with { InUse = i.Ssid == status.Ssid } })
                    .OrderByDescending(i => i.InUse).ToList();
                Networks.Clear();
                foreach (var i in items) Networks.Add(i);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (WifiException ex)
        {
            if (!_disposed) Show(ex.Message, error: true);
        }
        catch (Exception ex)
        {
            if (!_disposed) Show($"Couldn't scan: {ex.Message}", error: true);
        }
        finally
        {
            if (!_disposed) IsScanning = false;
            OnPropertyChanged(nameof(HasNoNetworks));
        }
    }

    private void Show(string message, bool error)
    {
        MessageIsError = error;
        Message = message;
    }

    private void CloseIfOpen()
    {
        if (!_disposed && _overlay?.Current == this) _overlay.Close();
    }

    internal static string Describe(WifiStatus? s) => s switch
    {
        { IsConnected: true, Ssid: { } ssid } => $"Connected to {ssid}",
        { IsConnected: true } => "Connected",
        { State: WifiLinkState.Connecting } => "Connecting…",
        { WiredConnected: true } => "Not connected (Ethernet is up)",
        { State: WifiLinkState.Unknown } or null => "Wi-Fi",
        _ => "Not connected",
    };

    public override ValueTask DisposeAsync()
    {
        if (!_disposed)
        {
            _disposed = true;
            _cts.Cancel();
            _cts.Dispose();
            _close.Dispose();
        }
        return base.DisposeAsync();
    }
}
