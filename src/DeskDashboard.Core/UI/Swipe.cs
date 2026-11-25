using Avalonia;
using Avalonia.Controls;

namespace DeskDashboard.Core.UI;

/// <summary>
/// <c>ui:Swipe.NoSwipe="True"</c> on a control that handles horizontal drags itself (the volume slider), so the pages
/// layer doesn't turn the page when the drag starts on it.
/// </summary>
public static class Swipe
{
    public static readonly AttachedProperty<bool> NoSwipeProperty =
        AvaloniaProperty.RegisterAttached<Control, bool>("NoSwipe", typeof(Swipe));

    public static bool GetNoSwipe(Control c) => c.GetValue(NoSwipeProperty);

    public static void SetNoSwipe(Control c, bool value) => c.SetValue(NoSwipeProperty, value);
}
