using Microsoft.AspNetCore.DataProtection;
using System.Reflection;
using DeskDashboard.Core.Diagnostics;
using DeskDashboard.Core.Layout;
using DeskDashboard.Core.Settings;
using DeskDashboard.Core.Time;
using DeskDashboard.Core.UI;
using DeskDashboard.Core.Kvm;
using DeskDashboard.Core.Weather;
using Microsoft.Extensions.Configuration.Json;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Options;

namespace DeskDashboard.App.Hosting;

/// <summary>Facts about this run, for /api/v1/health and the logs.</summary>
public sealed class AppInfo : IAppRuntimeInfo
{
    public string Version { get; } =
        typeof(AppInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
        ?? typeof(AppInfo).Assembly.GetName().Version?.ToString() ?? "0.0.0";

    public DateTimeOffset StartedAt { get; } = DateTimeOffset.UtcNow;

    public string DisplayMode { get; set; } = "starting";

    /// <summary>True when the UI runs on the panel through DRM (set before the host starts), false in a desktop window.</summary>
    public bool UsesDrm { get; set; }

    /// <summary>Milliseconds from process start to the first rendered frame (target: under 5 s on the Pi).</summary>
    public double? FirstFrameMs { get; set; }
}

public static class DeskDashHosting
{
    /// <summary>
    /// Configuration layers, later ones win (plan/06-deployment-and-operations.md § Configuration layering):
    /// 1. appsettings.json next to the app (shipped defaults) and appsettings.{Environment}.json
    /// 2. $DESKDASH_CONFIG_DIR/appsettings.{Environment}.json (bootstrap only: DRM card, port, logging)
    /// 3. {Storage:DataDir}/settings.json (everything the web admin site edits; survives deploys)
    /// 4. environment variables and command-line arguments
    /// Layers 2 and 3 reload on change.
    /// </summary>
    public static void AddDeskDashConfiguration(this WebApplicationBuilder builder)
    {
        var config = builder.Configuration;
        var extra = new List<IConfigurationSource>();

        var configDir = Environment.GetEnvironmentVariable("DESKDASH_CONFIG_DIR");
        if (!string.IsNullOrWhiteSpace(configDir) && Directory.Exists(configDir))
            extra.Add(JsonFile(configDir, $"appsettings.{builder.Environment.EnvironmentName}.json"));

        var dataDir = ResolveDataDir(config[$"{StorageOptions.SectionName}:{nameof(StorageOptions.DataDir)}"]);
        Directory.CreateDirectory(dataDir);
        extra.Add(JsonFile(dataDir, StorageOptions.SettingsFileName));

        // Insert after the last JSON file source, so environment variables and the command line still win.
        var sources = config.Sources;
        var insertAt = 0;
        for (int i = 0; i < sources.Count; i++)
        {
            if (sources[i] is JsonConfigurationSource)
                insertAt = i + 1;
        }
        foreach (var source in extra)
            sources.Insert(insertAt++, source);

        // Make sure everyone sees the same resolved data dir.
        builder.Services.PostConfigure<StorageOptions>(o => o.DataDir = dataDir);

        // Keys for the admin login cookie and anti-forgery tokens: next to settings.json, so sign-ins survive
        // restarts and deploys (and nothing depends on the service user's home directory).
        builder.Services.AddDataProtection()
            .SetApplicationName("DeskDashboard")
            .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(dataDir, "keys")));
    }

    /// <summary>The configured data dir, or the default: /var/lib/deskdashboard on Linux, %LOCALAPPDATA%\DeskDashboard elsewhere.</summary>
    public static string ResolveDataDir(string? configured)
    {
        if (!string.IsNullOrWhiteSpace(configured))
            return Path.GetFullPath(Environment.ExpandEnvironmentVariables(configured));
        return OperatingSystem.IsLinux()
            ? "/var/lib/deskdashboard"
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeskDashboard");
    }

    public static IServiceCollection AddDeskDashApp(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<AppInfo>();
        services.AddSingleton<IAppRuntimeInfo>(sp => sp.GetRequiredService<AppInfo>());
        services.AddSingleton<ISystemPower, SystemctlPower>();
        services.AddSingleton<ScreenshotService>();
        services.AddSingleton<IScreenshotService>(sp => sp.GetRequiredService<ScreenshotService>());
        services.AddSingleton(TimeProvider.System);
        services.Configure<StorageOptions>(configuration.GetSection(StorageOptions.SectionName));
        services.Configure<DisplayOptions>(configuration.GetSection(DisplayOptions.SectionName));
        services.AddSingleton<SettingsStore>();

        if (OperatingSystem.IsLinux())
            services.AddSingleton<ITimeSyncProbe, TimedatectlProbe>();
        else
            services.AddSingleton<ITimeSyncProbe, AlwaysSyncedProbe>();
        services.AddSingleton<TimeSyncMonitor>();
        services.AddSingleton<ITimeSyncStatus>(sp => sp.GetRequiredService<TimeSyncMonitor>());
        services.AddHostedService(sp => sp.GetRequiredService<TimeSyncMonitor>());

        services.Configure<ClockSettings>(configuration.GetSection(ClockSettings.SectionName));
        services.AddOptions<WeatherOptions>().Bind(configuration.GetSection(WeatherOptions.SectionName)).ValidateDataAnnotations();
        services.AddHttpClient<OpenMeteoClient>(http =>
        {
            http.Timeout = TimeSpan.FromSeconds(20);
            http.DefaultRequestHeaders.UserAgent.ParseAdd($"DeskDashboard/{typeof(DeskDashHosting).Assembly.GetName().Version?.ToString(3)}");
        });
        services.AddHttpClient<GeocodingClient>(http => http.Timeout = TimeSpan.FromSeconds(15));
        services.AddSingleton<ITimeZoneService, TimeZoneService>();
        services.AddSingleton<WeatherService>();
        services.AddSingleton<IWeatherService>(sp => sp.GetRequiredService<WeatherService>());
        services.AddHostedService(sp => sp.GetRequiredService<WeatherService>());

        services.AddOptions<KvmOptions>().Bind(configuration.GetSection(KvmOptions.SectionName)).ValidateDataAnnotations();
        services.AddSingleton<KvmStateService>();
        services.AddSingleton<IKvmState>(sp => sp.GetRequiredService<KvmStateService>());
        services.AddSingleton<IKvmSwitchDriver>(DeskDashboard.App.Kvm.GpioKvmSwitchDriver.Create);
        services.AddSingleton<KvmSwitchService>();
        services.AddSingleton<IKvmSwitch>(sp => sp.GetRequiredService<KvmSwitchService>());
        services.AddSingleton<DeskDashboard.Core.PcControl.PcControlState>();
        services.AddSingleton<DeskDashboard.App.Kvm.AgentConnections>();
        services.AddSingleton<DeskDashboard.Core.PcControl.IPcControl, DeskDashboard.App.Kvm.PcControlService>();
        services.Configure<DeskDashboard.Core.ContextPanels.ContextPanelOptions>(configuration.GetSection(DeskDashboard.Core.ContextPanels.ContextPanelOptions.SectionName));
        services.AddSingleton<DeskDashboard.Core.ContextPanels.ContextPanelState>();
        services.Configure<DeskDashboard.Core.Integrations.IntegrationOptions>(configuration.GetSection(DeskDashboard.Core.Integrations.IntegrationOptions.SectionName));
        services.AddSingleton<DeskDashboard.Core.Integrations.SlackState>();
        services.AddSingleton<DeskDashboard.Core.Integrations.ClaudeUsageState>();
        // Calendar (Phase 9): each PC's meetings from its agent, and the ICS feeds the Pi fetches.
        services.Configure<DeskDashboard.Core.Calendar.CalendarOptions>(configuration.GetSection(DeskDashboard.Core.Calendar.CalendarOptions.SectionName));
        services.AddSingleton<DeskDashboard.Core.Calendar.CalendarState>();
        services.AddSingleton<DeskDashboard.Core.Calendar.IcsCalendarService>();
        services.AddHostedService(sp => sp.GetRequiredService<DeskDashboard.Core.Calendar.IcsCalendarService>());
        services.AddSingleton(sp => new DeskDashboard.Core.ContextPanels.ContextPanelViewModel(
            sp.GetRequiredService<DeskDashboard.Core.ContextPanels.ContextPanelState>(), sp.GetRequiredService<IKvmState>(),
            sp.GetRequiredService<DeskDashboard.Core.PcControl.IPcControl>(), sp.GetRequiredService<IOverlayService>(),
            sp.GetRequiredService<IOptionsMonitor<DeskDashboard.Core.ContextPanels.ContextPanelOptions>>(), sp.GetRequiredService<TimeProvider>()));

        services.AddOptions<DeskDashboard.Core.Screen.ScreenOptions>().Bind(configuration.GetSection(DeskDashboard.Core.Screen.ScreenOptions.SectionName)).ValidateDataAnnotations();
        services.AddSingleton<DeskDashboard.App.Screen.ScreenBlackout>();
        services.AddSingleton<DeskDashboard.Core.Screen.IScreenPower>(DeskDashboard.App.Screen.ScreenPowerFactory.Create);
        services.AddSingleton(sp => new DeskDashboard.Core.Screen.ScreenPowerService(
            sp.GetRequiredService<IKvmState>(), sp.GetRequiredService<DeskDashboard.Core.Screen.IScreenPower>(),
            sp.GetRequiredService<IOptionsMonitor<DeskDashboard.Core.Screen.ScreenOptions>>(),
            sp.GetRequiredService<DeskDashboard.Core.ContextPanels.ContextPanelState>(), sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<ILogger<DeskDashboard.Core.Screen.ScreenPowerService>>()));

        services.Configure<DeskDashboard.Core.Screen.NightOptions>(configuration.GetSection(DeskDashboard.Core.Screen.NightOptions.SectionName));
        services.AddSingleton(sp => new DeskDashboard.Core.Screen.NightModeService(
            sp.GetRequiredService<IOptionsMonitor<DeskDashboard.Core.Screen.NightOptions>>(), sp.GetRequiredService<IWeatherService>(),
            sp.GetRequiredService<IOptionsMonitor<WeatherOptions>>(), sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<ILogger<DeskDashboard.Core.Screen.NightModeService>>()));

        services.AddSingleton<IOverlayService, OverlayService>();
        services.AddSingleton<ISystemStatus, SystemStatus>();
        services.AddSingleton<IWatchdogNotifier, SystemdWatchdogNotifier>();
        services.AddSingleton<ILivenessProbe, UiThreadProbe>();
        services.AddSingleton<ILivenessProbe, RenderProbe>();
        services.AddHostedService<WatchdogService>();
        services.AddSingleton<PiHealthMonitor>();
        services.AddHostedService(sp => sp.GetRequiredService<PiHealthMonitor>());
        // Wi-Fi recovery (Phase 10): nmcli on the Pi; on Windows IsSupported is false and the monitor does nothing.
        services.AddSingleton<DeskDashboard.Core.Network.IWifiControl>(sp =>
            new DeskDashboard.Core.Network.NmcliWifiControl(null, sp.GetRequiredService<ILogger<DeskDashboard.Core.Network.NmcliWifiControl>>()));
        services.AddSingleton<DeskDashboard.Core.Network.WifiMonitor>();
        services.AddHostedService(sp => sp.GetRequiredService<DeskDashboard.Core.Network.WifiMonitor>());
        services.AddSingleton<IAppControl, HostAppControl>();
        services.AddSingleton<DashboardViewModel>();
        return services;
    }

    private static JsonConfigurationSource JsonFile(string directory, string fileName) => new()
    {
        FileProvider = new PhysicalFileProvider(Path.GetFullPath(directory)),
        Path = fileName,
        Optional = true,
        ReloadOnChange = true,
    };
}

/// <summary>Restart = stop the host; systemd's Restart=always starts the app again.</summary>
internal sealed class HostAppControl(IHostApplicationLifetime lifetime, ILogger<HostAppControl> logger) : IAppControl
{
    public void RestartApp()
    {
        logger.LogInformation("Restart requested");
        lifetime.StopApplication();
    }
}
