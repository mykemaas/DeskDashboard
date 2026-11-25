using Avalonia.Controls;

namespace DeskDashboard.Widgets.Kvm;

public partial class KvmWidgetView : UserControl
{
    public KvmWidgetView()
    {
        InitializeComponent();
        // The view model tells the two buttons apart by where a tap lands, so it needs the height.
        SizeChanged += (_, e) =>
        {
            if (DataContext is KvmWidgetViewModel vm) vm.ViewHeight = e.NewSize.Height;
        };
        DataContextChanged += (_, _) =>
        {
            if (DataContext is KvmWidgetViewModel vm) vm.ViewHeight = Bounds.Height;
        };
    }
}
