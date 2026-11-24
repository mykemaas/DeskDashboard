using DeskDashboard.Core.Widgets;

namespace DeskDashboard.Widgets.Placeholder;

public sealed class PlaceholderWidgetOptions
{
    public string Title { get; set; } = "Coming soon";

    public string? Caption { get; set; }
}

/// <summary>Holds a widget's slot until the real widget exists, so the layout keeps its final widths.</summary>
public sealed class PlaceholderWidgetViewModel : WidgetViewModel
{
    public PlaceholderWidgetViewModel(PlaceholderWidgetOptions options)
    {
        Title = options.Title;
        Caption = options.Caption ?? "";
        Status = WidgetStatus.Ok;
    }

    public string Title { get; }

    public string Caption { get; }
}
