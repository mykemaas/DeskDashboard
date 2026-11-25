using Avalonia.Threading;
using DeskDashboard.App.Hosting;
using DeskDashboard.Core.Screen;
using Microsoft.Extensions.Options;

namespace DeskDashboard.App.Screen;

/// <summary>Whether the black overlay should cover the panel. <see cref="Views.ScreenLayer"/> draws it.</summary>
public sealed class ScreenBlackout
{
    private bool _black;

    public bool IsBlack => _black;

    /// <summary>Raised on any thread.</summary>
    public event EventHandler<bool>? Changed;

    /// <summary>Raised on the UI thread right after DPMS turned the panel back on (the screen layer checks rendering).</summary>
    public event EventHandler? Woke;

    public void NotifyWoke() => Woke?.Invoke(this, EventArgs.Empty);

    public void Set(bool black)
    {
        if (_black == black) return;
        _black = black;
        Changed?.Invoke(this, black);
    }
}

/// <summary>An opaque black layer over everything. The backlight stays on (a desktop window, or DPMS failed).</summary>
public sealed class BlackOverlayScreenPower(ScreenBlackout blackout) : IScreenPower
{
    public string Name => "Black overlay";

    public Task SetOnAsync(bool on)
    {
        blackout.Set(!on);
        return Task.CompletedTask;
    }
}

/// <summary>
/// DRM connector DPMS (Phase 0.6): the backlight goes fully dark and touch keeps working. If DPMS fails, it logs once
/// and uses the black overlay for the rest of the run: a dark screen matters more than how it's dark.
/// </summary>
public sealed class DrmDpmsScreenPower(string card, ScreenBlackout blackout, ILogger<DrmDpmsScreenPower> logger) : IScreenPower
{
    private volatile bool _failed;

    public string Name => _failed ? "Black overlay (DPMS failed)" : "DPMS";

    private int _sequence;

    public Task SetOnAsync(bool on)
    {
        var sequence = Interlocked.Increment(ref _sequence);
        // On the UI thread, beside Avalonia's own use of the DRM fd. Going dark waits 300 ms, so the frame that closes
        // overlays and shows Home is on screen before the output stops (a frame drawn while dark loses its page flip;
        // ScreenLayer recovers from that, but there's no need to cause it). A wake in the meantime cancels it.
        if (on) Dispatcher.UIThread.Post(() => Apply(true));
        else Dispatcher.UIThread.Post(() => DispatcherTimer.RunOnce(
            () => { if (sequence == Volatile.Read(ref _sequence)) Apply(false); }, TimeSpan.FromMilliseconds(300)));
        return Task.CompletedTask;
    }

    private bool _isOff;

    private void Apply(bool on)
    {
        if (!_failed)
        {
            if (on && !_isOff) return; // the off was cancelled before it happened
            var (ok, message) = Dpms.Set(card, on ? Dpms.On : Dpms.Off);
            if (ok)
            {
                _isOff = !on;
                logger.LogInformation("{Message}", message);
                if (on) blackout.NotifyWoke();
                return;
            }
            _failed = true;
            logger.LogError("DPMS failed, using the black overlay from now on: {Message}", message);
        }
        blackout.Set(!on);
    }
}

public static class ScreenPowerFactory
{
    /// <summary>
    /// <c>Screen:Method</c>, read once at startup: Auto is DPMS on the panel (DRM) and the black overlay on a desktop
    /// window. <see cref="ScreenMethod.None"/> is applied live by the service, so it gets the same hardware.
    /// </summary>
    public static IScreenPower Create(IServiceProvider sp)
    {
        var method = sp.GetRequiredService<IOptions<ScreenOptions>>().Value.Method;
        var info = sp.GetRequiredService<AppInfo>();
        var blackout = sp.GetRequiredService<ScreenBlackout>();
        var dpms = method == ScreenMethod.Dpms || (method is ScreenMethod.Auto or ScreenMethod.None && info.UsesDrm);
        if (dpms && info.UsesDrm)
            return new DrmDpmsScreenPower(sp.GetRequiredService<IOptions<DisplayOptions>>().Value.DrmCard, blackout,
                sp.GetRequiredService<ILogger<DrmDpmsScreenPower>>());
        return new BlackOverlayScreenPower(blackout);
    }
}
