namespace DeskDashboard.Core.Widgets;

/// <summary>Where a widget's data stands. <see cref="UI.WidgetHost"/> draws the matching chrome.</summary>
public enum WidgetStatus
{
    /// <summary>No data yet.</summary>
    Loading,

    /// <summary>Fresh data.</summary>
    Ok,

    /// <summary>Showing older data (for example, the last fetch failed but a cache exists).</summary>
    Stale,

    /// <summary>No usable data. The card shows <see cref="WidgetViewModel.ErrorMessage"/>.</summary>
    Error,
}

/// <summary>How <see cref="UI.WidgetHost"/> frames a widget.</summary>
public enum WidgetChrome
{
    /// <summary>A rounded surface card with padding (the default).</summary>
    Card,

    /// <summary>No card. The widget draws its own surfaces (the KVM's two buttons are the cards).</summary>
    None,
}
