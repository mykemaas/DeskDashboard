using DeskDashboard.App.Hosting;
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
    string Environment);

/// <summary>The embedded HTTP API (plan/03-dashboard-app.md § Embedded HTTP API). Phase 1: health only.</summary>
public static class ApiEndpoints
{
    public static WebApplication MapDeskDashApi(this WebApplication app)
    {
        var api = app.MapGroup("/api/v1");

        api.MapGet("/health", (AppInfo info, ITimeSyncStatus sync, TimeProvider time, IHostEnvironment env) =>
            new HealthResponse(
                "ok",
                info.Version,
                info.StartedAt,
                Math.Round((time.GetUtcNow() - info.StartedAt).TotalSeconds, 1),
                info.DisplayMode,
                info.FirstFrameMs is { } ms ? Math.Round(ms) : null,
                sync.IsSynchronized,
                env.EnvironmentName));

        return app;
    }
}
