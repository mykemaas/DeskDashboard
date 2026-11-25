using DeskDashboard.App.Hosting;
using DeskDashboard.Core.Diagnostics;
using DeskDashboard.Core.Settings;
using DeskDashboard.Core.Time;

namespace DeskDashboard.App.Api;

public sealed record HealthResponse(
    string Status,
    string Version,
    DateTimeOffset StartedAt,
    double UptimeSeconds,
    string DisplayMode,
    double? FirstFrameMs,
    bool ClockSynchronized,
    string Environment,
    string Screen);

/// <summary>The embedded HTTP API (plan/03-dashboard-app.md § Embedded HTTP API). Phase 1: health only.</summary>
public static class ApiEndpoints
{
    public static WebApplication MapDeskDashApi(this WebApplication app)
    {
        var api = app.MapGroup("/api/v1");

        api.MapGet("/health", (AppInfo info, ITimeSyncStatus sync, TimeProvider time, IHostEnvironment env,
            DeskDashboard.Core.Screen.ScreenPowerService screen) =>
            new HealthResponse(
                "ok",
                info.Version,
                info.StartedAt,
                Math.Round((time.GetUtcNow() - info.StartedAt).TotalSeconds, 1),
                info.DisplayMode,
                info.FirstFrameMs is { } ms ? Math.Round(ms) : null,
                sync.IsSynchronized,
                env.EnvironmentName,
                $"{screen.Current.State} ({screen.MethodName})"));

        // The watchdog's test hook: localhost only, and only while the flag file exists (see TestHang).
        api.MapPost("/debug/hang-ui/{seconds:int}", (int seconds, HttpContext http, ILoggerFactory logs) =>
            TestHang.Handle(seconds, http, logs.CreateLogger("DeskDashboard.Watchdog")));
        api.MapPost("/debug/screen/{action}", (string action, HttpContext http, DeskDashboard.Core.Screen.ScreenPowerService screen) =>
            TestHang.Screen(action, http, screen));

        // Screen power, for testing and the admin site: off (until a PC wakes or a tap), on, keep-on/{true|false}.
        api.MapPost("/screen/{action}/{arg?}", (string action, string? arg, DeskDashboard.Core.Screen.ScreenPowerService screen) =>
        {
            switch (action)
            {
                case "off": screen.TurnOffNow(); break;
                case "on": screen.Wake("API"); break;
                case "keep-on": screen.SetKeepOn(arg is not "false"); break;
                default: return Results.NotFound();
            }
            return Results.Ok(new { state = screen.Current.State.ToString(), screen.Current.Reason });
        }).RequireAuthorization(Kvm.KvmApi.ControlPolicy);

        // The admin cookie or an agent token (plan/design/02 § endpoints: "Cookie or bearer").
        api.MapGet("/screenshot", async (IScreenshotService screenshots, HttpContext http) =>
            await screenshots.CaptureAsync(http.RequestAborted) is { } png
                ? Results.File(png, "image/png")
                : Results.StatusCode(StatusCodes.Status503ServiceUnavailable))
            .RequireAuthorization(Kvm.KvmApi.ControlPolicy);

        // Show a page on the panel (0 = Home): testing and the admin site. Admin cookie or agent token.
        api.MapPost("/ui/page/{index:int}", async (int index, DeskDashboard.Core.Layout.DashboardViewModel dashboard) =>
        {
            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => dashboard.GoTo(index));
            return new { page = await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => dashboard.CurrentIndex) };
        }).RequireAuthorization(Kvm.KvmApi.ControlPolicy);

        // The context panel's gestures, for testing and screenshots: minimise, restore, dismiss, tab/{n}, page/{next|prev}.
        api.MapPost("/ui/panel/{action}/{arg?}", async (string action, string? arg, DeskDashboard.Core.ContextPanels.ContextPanelViewModel panel) =>
            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() =>
            {
                switch (action)
                {
                    case "minimise": panel.Minimise(); break;
                    case "restore": panel.Restore(); break;
                    case "dismiss": panel.Dismiss(); break;
                    case "tab" when int.TryParse(arg, out var tab): panel.SelectTab(tab); break;
                    case "page": panel.TurnPage(arg == "prev" ? -1 : 1); break;
                    default: return Results.NotFound();
                }
                return Results.Ok(new { mode = panel.Mode.ToString(), profile = panel.ProfileId, page = panel.PageText });
            })).RequireAuthorization(Kvm.KvmApi.ControlPolicy);

        api.MapGet("/settings/export", async (SettingsStore store, HttpContext http) =>
        {
            var json = (await store.ReadAsync(http.RequestAborted)).ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
            return Results.File(System.Text.Encoding.UTF8.GetBytes(json), "application/json", $"deskdashboard-settings-{DateTime.Now:yyyyMMdd-HHmm}.json");
        }).RequireAuthorization();

        return app;
    }
}
