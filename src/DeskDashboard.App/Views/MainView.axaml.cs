using Avalonia.Controls;
using DeskDashboard.Core.UI;

namespace DeskDashboard.App.Views;

public partial class MainView : UserControl
{
    public MainView()
    {
        InitializeComponent();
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
        set => Overlay.Service = value;
    }
}
