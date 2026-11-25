using Avalonia;
using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Media;

namespace DeskDashboard.Widgets.Clock;

public partial class InfoSheetView : UserControl
{
    /// <summary>"NTP synced" in --ok, "Not synced" in --warn.</summary>
    public static readonly IValueConverter SyncBrush = new FuncValueConverter<bool, IBrush?>(synced =>
        Application.Current?.TryGetResource(synced ? "OkBrush" : "WarnBrush", Application.Current.ActualThemeVariant, out var b) == true
            ? b as IBrush
            : null);

    public InfoSheetView()
    {
        InitializeComponent();
    }
}
