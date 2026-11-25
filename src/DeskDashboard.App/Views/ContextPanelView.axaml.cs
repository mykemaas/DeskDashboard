using Avalonia.Controls;
using Avalonia.Interactivity;
using DeskDashboard.Core.ContextPanels;

namespace DeskDashboard.App.Views;

public partial class ContextPanelView : UserControl
{
    public ContextPanelView()
    {
        InitializeComponent();
        MinimiseButton.Click += (_, _) => (DataContext as ContextPanelViewModel)?.Minimise();
    }

    private void OnTileClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is ContextPanelViewModel vm && (sender as Control)?.DataContext is ContextPanelTile tile)
            _ = vm.TapAsync(tile);
    }

    private void OnTabClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is ContextPanelViewModel vm && (sender as Control)?.DataContext is ContextPanelTab tab)
            vm.SelectTab(tab.Index);
    }
}
