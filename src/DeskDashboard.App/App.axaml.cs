using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Threading;
using DeskDashboard.App.Hosting;
using DeskDashboard.App.Views;
using DeskDashboard.Core.UI;
using DeskDashboard.Core.Layout;
using Microsoft.Extensions.Options;

namespace DeskDashboard.App;

public partial class App : Application
{
    private readonly IServiceProvider? _services;

    // For the XAML previewer only.
    public App() : this(null) { }

    public App(IServiceProvider? services)
    {
        _services = services;
    }

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (_services is null)
        {
            base.OnFrameworkInitializationCompleted();
            return;
        }

        var display = _services.GetRequiredService<IOptions<DisplayOptions>>().Value;
        var dashboard = _services.GetRequiredService<DashboardViewModel>();
        var view = new MainView
        {
            DataContext = dashboard,
            Width = display.Width,
            Height = display.Height,
            OverlayService = _services.GetRequiredService<IOverlayService>(),
            ContextPanel = _services.GetRequiredService<DeskDashboard.Core.ContextPanels.ContextPanelViewModel>(),
        };
        _services.GetRequiredService<ScreenshotService>().Target = view;
        view.ConnectSlackBanner(_services);
        view.ConnectScreenPower(_services);
        view.ConnectNightMode(_services);

        // Subscribe before assigning the view: in DRM (single-view) mode the TopLevel already exists, so the view
        // is attached synchronously on assignment and a later subscription would miss the event.
        view.AttachedToVisualTree += (_, _) => TopLevel.GetTopLevel(view)?.RequestAnimationFrame(_ =>
        {
            var info = _services.GetRequiredService<AppInfo>();
            info.FirstFrameMs ??= Program.SinceProcessStart.TotalMilliseconds;
            _services.GetRequiredService<ILogger<App>>().LogInformation("First frame after {Ms:F0} ms", info.FirstFrameMs);
        });

        switch (ApplicationLifetime)
        {
            case IClassicDesktopStyleApplicationLifetime desktop:
                desktop.MainWindow = new MainWindow { Content = view };
                break;
            case ISingleViewApplicationLifetime single:
                single.MainView = display.RotationStrategy == RotationStrategy.RootTransform && display.Rotation != 0
                    ? new LayoutTransformControl { LayoutTransform = new RotateTransform(display.Rotation), Child = view }
                    : view;
                break;
        }

        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                await dashboard.LoadAsync();
            }
            catch (Exception ex)
            {
                _services.GetRequiredService<ILogger<App>>().LogError(ex, "Loading the layout failed");
            }
        });

        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>Closes the UI from any thread (used when the host is stopping, for example on SIGTERM).</summary>
    public static void RequestShutdown() => Dispatcher.UIThread.Post(() =>
    {
        Console.WriteLine($"RequestShutdown on the UI thread: lifetime {Current?.ApplicationLifetime?.GetType().Name ?? "none"}");
        if (Current?.ApplicationLifetime is IControlledApplicationLifetime lifetime)
            lifetime.Shutdown();
        else
            Environment.Exit(0);
    });
}
