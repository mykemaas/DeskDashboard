using Avalonia;
using Avalonia.Controls;
using Avalonia.Data.Converters;

namespace DeskDashboard.Widgets.Weather;

public partial class WeatherDetailView : UserControl
{
    /// <summary>Today's column gets a 2 px outline (mockup <c>.wd-week .d.today</c>).</summary>
    public static readonly IValueConverter TodayBorder =
        new FuncValueConverter<bool, Thickness>(today => today ? new Thickness(2) : new Thickness(0));

    public WeatherDetailView()
    {
        InitializeComponent();
    }
}
