using DeskDashboard.Core.Widgets;

namespace DeskDashboard.Core.UI;

/// <summary>
/// The full-screen overlay layer (plan/design/02-components.md § Overlay): one overlay at a time, shown over the
/// pages. The overlay's view model is owned by the service and disposed when it closes.
/// </summary>
public interface IOverlayService
{
    /// <summary>The open overlay's view model, or null.</summary>
    WidgetViewModel? Current { get; }

    /// <summary>Raised on the UI thread when an overlay opens or closes.</summary>
    event EventHandler? Changed;

    /// <summary>Opens <paramref name="content"/>, closing any open overlay first.</summary>
    void Show(WidgetViewModel content);

    /// <summary>Closes the open overlay, if any.</summary>
    void Close();
}

public sealed class OverlayService : IOverlayService
{
    public WidgetViewModel? Current { get; private set; }

    public event EventHandler? Changed;

    public void Show(WidgetViewModel content)
    {
        var previous = Current;
        Current = content;
        _ = previous?.DisposeAsync();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Close()
    {
        if (Current is not { } closing) return;
        Current = null;
        Changed?.Invoke(this, EventArgs.Empty);
        _ = closing.DisposeAsync();
    }
}
