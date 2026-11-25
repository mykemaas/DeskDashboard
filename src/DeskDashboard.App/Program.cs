using System.Diagnostics;
using Avalonia;
using Avalonia.LinuxFramebuffer;
using Avalonia.Media;
using Avalonia.Platform;
using DeskDashboard.Admin;
using DeskDashboard.App.Api;
using DeskDashboard.App.Hosting;
using DeskDashboard.App.Kvm;
using DeskDashboard.Core.Diagnostics;
using DeskDashboard.Widgets;
using Microsoft.Extensions.Options;

namespace DeskDashboard.App;

public static class Program
{
    /// <summary>Time since the OS started the process (includes runtime startup, unlike a stopwatch started in Main).</summary>
    internal static TimeSpan SinceProcessStart
    {
        get
        {
            using var self = Process.GetCurrentProcess();
            return DateTime.Now - self.StartTime;
        }
    }

    [STAThread]
    public static int Main(string[] args)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            Args = args,
            ContentRootPath = AppContext.BaseDirectory, // find appsettings.json next to the binary, whatever the working dir
        });
        builder.AddDeskDashConfiguration();
        // The admin System page's live log tail (the last 500 lines, in memory).
        var logBuffer = new LogBuffer();
        builder.Services.AddSingleton(logBuffer);
        builder.Logging.AddProvider(new LogBufferProvider(logBuffer));
        builder.Host.UseSystemd(); // no-op unless running under systemd
        builder.Services.AddDeskDashApp(builder.Configuration);
        builder.Services.AddBuiltInWidgets();
        builder.Services.AddDeskDashAdmin();
        builder.Services.AddKvmApi();
        builder.WebHost.UseUrls(builder.Configuration["Api:Urls"] ?? "http://0.0.0.0:80");

        var web = builder.Build();
        web.UseDeskDashAdmin();
        web.MapDeskDashApi();
        web.MapKvmApi();
        web.MapDeskDashAdmin();
        var log = web.Services.GetRequiredService<ILoggerFactory>().CreateLogger("DeskDashboard");
        var uiLog = web.Services.GetRequiredService<ILoggerFactory>().CreateLogger("DeskDashboard.UI");
        DeskDashboard.App.Views.PagesHost.Log = message => uiLog.LogInformation("{Message}", message);
        // Open the KVM button's GPIO pin now (driven low), not on the first tap.
        web.Services.GetRequiredService<DeskDashboard.Core.Kvm.IKvmSwitch>();

        var display = web.Services.GetRequiredService<IOptions<DisplayOptions>>().Value;
        var info = web.Services.GetRequiredService<AppInfo>();
        var useDrm = args.Contains("--drm") || (OperatingSystem.IsLinux() && IsHeadless());
        info.UsesDrm = useDrm; // before anything can resolve the screen power (it picks DPMS or the black overlay)

        // Start Kestrel and the background services without blocking; the UI owns the main thread.
        web.StartAsync().GetAwaiter().GetResult();

        info.DisplayMode = useDrm ? $"drm {display.DrmCard} rotation {display.Rotation} {display.RotationStrategy}" : "desktop";
        log.LogInformation("DeskDashboard {Version} starting UI: {Mode}", info.Version, info.DisplayMode);

        // SIGTERM (systemctl stop) stops the host; close the UI so Main can finish shutting down.
        var lifetime = web.Services.GetRequiredService<IHostApplicationLifetime>();
        lifetime.ApplicationStopping.Register(() =>
        {
            log.LogInformation("Host stopping: closing the UI");
            App.RequestShutdown();
        });

        var exit = -1;
        try
        {
            var avalonia = BuildAvaloniaApp(web.Services);
            exit = useDrm
                ? avalonia.StartLinuxDrm(args, card: display.DrmCard, connectorsForceProbe: display.ConnectorsForceProbe, options: DrmOptions(display))
                : avalonia.StartWithClassicDesktopLifetime(args);
        }
        catch (Exception ex)
        {
            log.LogCritical(ex, "The UI failed");
            exit = 1;
        }
        finally
        {
            log.LogInformation("UI exited ({Exit}); stopping the host", exit);
            // Run on the thread pool: the main thread still carries Avalonia's SynchronizationContext, and its
            // dispatcher has stopped, so any continuation posted there would never run (systemd then kills us).
            Task.Run(async () =>
            {
                await web.StopAsync(TimeSpan.FromSeconds(5));
                log.LogInformation("Host stopped");
                await web.DisposeAsync();
            }).GetAwaiter().GetResult();
        }
        return exit;
    }

    // Also used by the Avalonia previewer.
    public static AppBuilder BuildAvaloniaApp() => BuildAvaloniaApp(null);

    private static AppBuilder BuildAvaloniaApp(IServiceProvider? services) =>
        AppBuilder.Configure(() => new App(services))
            .UsePlatformDetect()
            // The Pi has almost no fonts; never depend on them.
            .With(new FontManagerOptions { DefaultFamilyName = "avares://DeskDashboard.App/Assets/Fonts#Inter" })
            .LogToTrace();

    private static DrmOutputOptions DrmOptions(DisplayOptions display) => new()
    {
        Scaling = 1.0,
        Orientation = display.RotationStrategy == RotationStrategy.Backend
            ? display.Rotation switch
            {
                90 => SurfaceOrientation.Rotation90,
                180 => SurfaceOrientation.Rotation180,
                270 => SurfaceOrientation.Rotation270,
                _ => SurfaceOrientation.Rotation0,
            }
            : SurfaceOrientation.Rotation0,
    };

    private static bool IsHeadless() =>
        string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY")) &&
        string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"));
}
