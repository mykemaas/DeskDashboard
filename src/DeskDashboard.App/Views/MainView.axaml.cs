using Avalonia.Controls;
using DeskDashboard.Core.Layout;
using DeskDashboard.Core.UI;

namespace DeskDashboard.App.Views;

public partial class MainView : UserControl
{
    public MainView()
    {
        InitializeComponent();
        // Any touch restarts the 30 s countdown back to Home (design/03).
        AddHandler(PointerPressedEvent, (_, _) => (DataContext as DashboardViewModel)?.NoteActivity(),
            Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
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

    /// <summary>The page dots hide under an overlay (design/02 § Page dots).</summary>
    private void OnOverlayChanged(object? sender, EventArgs e) => Dots.Opacity = Overlay.Service?.Current is null ? 1 : 0;
}
