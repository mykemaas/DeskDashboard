using Avalonia;
using Avalonia.Controls;

namespace DeskDashboard.Widgets.Weather;

public partial class WeatherWidgetView : UserControl
{
    /// <summary>Below this width the 3-day strip is hidden (plan/design/02-components.md § Weather tile).</summary>
    public const double DayStripMinWidth = 600;

    public WeatherWidgetView()
    {
        InitializeComponent();
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        DayStrip.IsVisible = e.NewSize.Width >= DayStripMinWidth - 48; // the card's 24 px padding on each side
    }
}
