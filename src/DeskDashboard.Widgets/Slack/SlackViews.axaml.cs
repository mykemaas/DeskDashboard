using Avalonia.Controls;
using Avalonia.Input;

namespace DeskDashboard.Widgets.Slack;

public partial class SlackItemView : UserControl
{
    public SlackItemView() => InitializeComponent();
}

public partial class SlackWidgetView : UserControl
{
    public SlackWidgetView() => InitializeComponent();
}

public partial class SlackFeedView : UserControl
{
    public SlackFeedView() => InitializeComponent();

    private void OnItemTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is SlackFeedViewModel feed && (sender as Control)?.DataContext is SlackItemViewModel item)
            _ = feed.OpenAsync(item);
    }
}
