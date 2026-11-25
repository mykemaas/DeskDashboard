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
