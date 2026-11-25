using Avalonia.Controls;
using DeskDashboard.Core.ContextPanels;
using DeskDashboard.Core.Layout;
using DeskDashboard.Core.UI;

namespace DeskDashboard.App.Views;

public partial class MainView : UserControl
{
    public MainView()
    {
        InitializeComponent();
        // Any touch restarts the 30 s countdown back to Home (design/03) and the screen's grace period. A touch on
        // the dark screen only wakes it: the screen layer's catcher takes it (plan/04 § Screen power).
        AddHandler(PointerPressedEvent, (_, _) =>
        {
            ScreenPower.Service?.NoteTouch();
            (DataContext as DashboardViewModel)?.NoteActivity();
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
        Dots.Tapped += (_, e) => { (DataContext as DashboardViewModel)?.NextPageWrapping(); e.Handled = true; };
        // A tap on a widget with a detail view opens that detail in the overlay.
        AddHandler(WidgetHost.DetailRequestedEvent, (_, e) =>
        {
            if (Overlay.Service is { } overlay && e.Widget.CreateDetailViewModel() is { } detail)
                overlay.Show(detail);
        });
    }

    /// <summary>Connects the overlay layer to the app's overlay service.</summary>
    public IOverlayService? OverlayService
    {
        get => Overlay.Service;
        set
        {
            if (Overlay.Service is { } old) old.Changed -= OnOverlayChanged;
            Overlay.Service = value;
            if (value is not null) value.Changed += OnOverlayChanged;
        }
    }

    /// <summary>Connects the Slack banner to the app's services; tapping it opens the Slack feed.</summary>
    public void ConnectSlackBanner(IServiceProvider services)
    {
        var slack = services.GetService(typeof(DeskDashboard.Core.Integrations.SlackState)) as DeskDashboard.Core.Integrations.SlackState;
        var kvm = services.GetService(typeof(DeskDashboard.Core.Kvm.IKvmState)) as DeskDashboard.Core.Kvm.IKvmState;
        var pc = services.GetService(typeof(DeskDashboard.Core.PcControl.IPcControl)) as DeskDashboard.Core.PcControl.IPcControl;
        if (slack is null || kvm is null || pc is null) return;
        Banner.Options = services.GetService(typeof(Microsoft.Extensions.Options.IOptionsMonitor<DeskDashboard.Core.Integrations.IntegrationOptions>))
            as Microsoft.Extensions.Options.IOptionsMonitor<DeskDashboard.Core.Integrations.IntegrationOptions>;
        Banner.Kvm = kvm;
        Banner.Night = services.GetService(typeof(DeskDashboard.Core.Screen.NightModeService)) as DeskDashboard.Core.Screen.NightModeService;
        Banner.Screen = services.GetService(typeof(DeskDashboard.Core.Screen.ScreenPowerService)) as DeskDashboard.Core.Screen.ScreenPowerService;
        Banner.ContextPanel = Context.Panel;
        Banner.OpenFeed = () => Overlay.Service?.Show(new DeskDashboard.Widgets.Slack.SlackFeedViewModel(slack, kvm, pc));
        Banner.Slack = slack;
    }

    /// <summary>Connects the screen layer to the screen-power service. When the screen turns off, overlays close and Home shows.</summary>
    public void ConnectScreenPower(IServiceProvider services)
    {
        ScreenPower.Options = services.GetService(typeof(Microsoft.Extensions.Options.IOptionsMonitor<DeskDashboard.Core.Screen.ScreenOptions>))
            as Microsoft.Extensions.Options.IOptionsMonitor<DeskDashboard.Core.Screen.ScreenOptions>;
        ScreenPower.Blackout = services.GetService(typeof(DeskDashboard.App.Screen.ScreenBlackout)) as DeskDashboard.App.Screen.ScreenBlackout;
        ScreenPower.Log = PagesHost.Log;
        ScreenPower.KickFlip = DeskDashboard.App.Screen.Dpms.KickFlip;
        var app = services.GetService(typeof(DeskDashboard.Core.Diagnostics.IAppControl)) as DeskDashboard.Core.Diagnostics.IAppControl;
        ScreenPower.RenderingStuck = () => app?.RestartApp();
        ScreenPower.TurnedOff = () =>
        {
            Overlay.Service?.Close();
            Banner.Hide();
            (DataContext as DashboardViewModel)?.GoHome();
        };
        ScreenPower.Service = services.GetService(typeof(DeskDashboard.Core.Screen.ScreenPowerService)) as DeskDashboard.Core.Screen.ScreenPowerService;
    }

    /// <summary>Connects the night palette switch (with its cross-fade) to the night-mode service.</summary>
    public void ConnectNightMode(IServiceProvider services)
    {
        Fade.Target = this;
        Fade.CanAnimate = () => ScreenPower.Service?.Current.IsOn != false;
        Fade.Night = services.GetService(typeof(DeskDashboard.Core.Screen.NightModeService)) as DeskDashboard.Core.Screen.NightModeService;
    }

    /// <summary>Connects the context layer to the app's context-panel view model.</summary>
    public ContextPanelViewModel? ContextPanel
    {
        get => Context.Panel;
        set
        {
            if (Context.Panel is { } old) old.PropertyChanged -= OnContextChanged;
            Context.Panel = value;
            if (value is not null) value.PropertyChanged += OnContextChanged;
            UpdateChrome();
        }
    }

    private void OnOverlayChanged(object? sender, EventArgs e) => UpdateChrome();

    private void OnContextChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ContextPanelViewModel.Mode)) UpdateChrome();
    }

    /// <summary>
    /// The page dots hide under an overlay or a context panel (design/02 § Page dots); with the edge tab showing, the
    /// pages make room for it on the right (design/02 § Context panel).
    /// </summary>
    private void UpdateChrome()
    {
        Dots.Opacity = Overlay.Service?.Current is null && Context.Panel?.IsShown != true ? 1 : 0;
        Pages.Margin = new Avalonia.Thickness(0, 0, Context.Panel?.IsMinimised == true ? ContextLayer.TabWidth : 0, 0);
    }
}
