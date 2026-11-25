using Avalonia.Controls;

namespace DeskDashboard.Widgets.PcControls;

public partial class PcControlsWidgetView : UserControl
{
    private const double Tile = 120, Gap = 12;

    public PcControlsWidgetView()
    {
        InitializeComponent();
        Slider.Dragged += (value, final) => (DataContext as PcControlsWidgetViewModel)?.OnSliderDragged(value, final);
        // As many 120 px tiles as fit, "More" included.
        TileArea.SizeChanged += (_, e) => UpdateCapacity(e.NewSize.Width);
        DataContextChanged += (_, _) => UpdateCapacity(TileArea.Bounds.Width);
    }

    private void UpdateCapacity(double width)
    {
        if (DataContext is PcControlsWidgetViewModel vm && width > 0)
            vm.TileCapacity = Math.Max(1, (int)((width + Gap) / (Tile + Gap)));
    }
}
