using System.Globalization;
using System.Net;
using Avalonia.Controls;
using Avalonia.Threading;
using DeskDashboard.Core.Diagnostics;
using DeskDashboard.Core.Screen;
using Microsoft.Extensions.Hosting.Systemd;

namespace DeskDashboard.App.Hosting;

/// <summary>systemd's watchdog: on when the unit has <c>WatchdogSec</c> (systemd then sets <c>WATCHDOG_USEC</c>).</summary>
public sealed class SystemdWatchdogNotifier : IWatchdogNotifier
{
    private readonly SystemdNotifier _notifier = new();

    public SystemdWatchdogNotifier()
    {
        var usec = Environment.GetEnvironmentVariable("WATCHDOG_USEC");
        if (_notifier.IsEnabled && long.TryParse(usec, NumberStyles.Integer, CultureInfo.InvariantCulture, out var us) && us > 0)
        {
            Enabled = true;
            Interval = TimeSpan.FromTicks(Math.Max(TimeSpan.TicksPerSecond, us * 10 / 2)); // ping at half the timeout
        }
    }

    public bool Enabled { get; }
    public TimeSpan Interval { get; } = TimeSpan.FromSeconds(10);

    public void Ping() => _notifier.Notify(new ServiceState("WATCHDOG=1"));
}

/// <summary>
/// Until the first frame, the probes leave Avalonia alone: touching <c>Dispatcher.UIThread</c> from a pool thread before
/// Avalonia starts binds the dispatcher to that thread, and the real UI thread then fails to start ("a different thread
/// owns it"; found on the Pi, Phase 7.2). The UI not starting within a minute is a failure in its own right.
/// </summary>
internal static class UiStarted
{
    public static readonly TimeSpan Grace = TimeSpan.FromSeconds(60);

    /// <summary>null: up, check it. "": still starting, skip. Otherwise: why it's a failure.</summary>
    public static string? Check(AppInfo info) =>
        info.FirstFrameMs is not null ? null :
        DateTimeOffset.UtcNow - info.StartedAt < Grace ? "" :
        $"the UI hasn't drawn a frame {Grace.TotalSeconds:0} s after start";
}

/// <summary>The UI thread runs a posted job within the timeout (input, layout and bindings depend on it).</summary>
public sealed class UiThreadProbe(AppInfo info) : ILivenessProbe
{
    public async Task<string?> CheckAsync(TimeSpan timeout, CancellationToken ct)
    {
        if (UiStarted.Check(info) is { } starting) return starting.Length == 0 ? null : starting;
        var job = Dispatcher.UIThread.InvokeAsync(() => { }).GetTask();
        var done = await Task.WhenAny(job, Task.Delay(timeout, ct)).ConfigureAwait(false);
        return done == job ? null : $"the UI thread didn't answer within {timeout.TotalSeconds:0} s";
    }
}

/// <summary>
/// While the screen is on, a requested animation frame arrives within the timeout: the render loop is alive. Skipped
/// while dark, when rendering is stalled by design until the next wake (see ScreenLayer.CheckRendering).
/// </summary>
public sealed class RenderProbe(AppInfo info, ScreenshotService screenshots, ScreenPowerService screen) : ILivenessProbe
{
    public async Task<string?> CheckAsync(TimeSpan timeout, CancellationToken ct)
    {
        if (info.FirstFrameMs is null) return null; // UiThreadProbe reports a UI that never starts
        if (!screen.Current.IsOn || screenshots.Target is not { } view) return null;
        var frame = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Dispatcher.UIThread.Post(() =>
        {
            if (TopLevel.GetTopLevel(view) is { } top) top.RequestAnimationFrame(_ => frame.TrySetResult());
            else frame.TrySetResult(); // not attached yet: nothing to render
        });
        var done = await Task.WhenAny(frame.Task, Task.Delay(timeout, ct)).ConfigureAwait(false);
        if (done == frame.Task) return null;
        // Still dark-on-purpose, or turned off meanwhile? Not a hang.
        return screen.Current.IsOn ? $"no frame rendered within {timeout.TotalSeconds:0} s" : null;
    }
}

/// <summary>
/// A test hook for the watchdog (Phase 7.2): <c>POST /api/v1/debug/hang-ui/{seconds}</c> blocks the UI thread. It
/// answers only to requests from this machine, and only while <see cref="FlagFile"/> exists, so it's off unless
/// someone with a shell on the Pi turns it on for a test.
/// </summary>
public static class TestHang
{
    public const string FlagFile = "/tmp/deskdash-allow-test-hang";

    /// <summary>True for a request from this machine while the flag file exists.</summary>
    public static bool Allowed(HttpContext http) =>
        http.Connection.RemoteIpAddress is { } remote && IPAddress.IsLoopback(remote) && File.Exists(FlagFile);

    /// <summary><c>POST /api/v1/debug/screen/{off|on}</c>: the dark-screen half of the watchdog test, same guard.</summary>
    public static IResult Screen(string action, HttpContext http, ScreenPowerService screen)
    {
        if (!Allowed(http)) return Results.NotFound();
        if (action == "off") screen.TurnOffNow(); else if (action == "on") screen.Wake("test hook"); else return Results.NotFound();
        return Results.Ok(new { state = screen.Current.State.ToString() });
    }

    public static IResult Handle(int seconds, HttpContext http, ILogger logger)
    {
        if (!Allowed(http))
            return Results.NotFound();
        seconds = Math.Clamp(seconds, 1, 120);
        logger.LogWarning("Test hang: blocking the UI thread for {Seconds} s (requested locally)", seconds);
        Dispatcher.UIThread.Post(() => Thread.Sleep(TimeSpan.FromSeconds(seconds)));
        return Results.Ok(new { blocking = seconds });
    }
}
