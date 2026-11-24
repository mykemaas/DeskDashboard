using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using DeskDashboard.Core.Widgets;

namespace DeskDashboard.Core.UI;

/// <summary>
/// Wraps every widget instance: the card chrome, the error state, and tap/long-press routing to the view model
/// (plan/design/02-components.md § WidgetHost). Its template is in Styles/WidgetHost.axaml.
/// </summary>
public class WidgetHost : ContentControl
{
    private Point _pressPosition;

    public static readonly StyledProperty<WidgetStatus> StatusProperty =
        AvaloniaProperty.Register<WidgetHost, WidgetStatus>(nameof(Status));

    public static readonly StyledProperty<string?> ErrorMessageProperty =
        AvaloniaProperty.Register<WidgetHost, string?>(nameof(ErrorMessage));

    public static readonly StyledProperty<WidgetChrome> ChromeProperty =
        AvaloniaProperty.Register<WidgetHost, WidgetChrome>(nameof(Chrome));

    public WidgetHost()
    {
        InputElement.SetIsHoldingEnabled(this, true);
        InputElement.SetIsHoldWithMouseEnabled(this, true); // so long-press can be tried with a mouse on the dev PC
        Tapped += OnTapped;
        Holding += OnHolding;
        // Holding events carry no position, so remember where the press started.
        AddHandler(PointerPressedEvent, (_, e) => _pressPosition = e.GetPosition(this), handledEventsToo: true);
    }

    public WidgetStatus Status
    {
        get => GetValue(StatusProperty);
        set => SetValue(StatusProperty, value);
    }

    public string? ErrorMessage
    {
        get => GetValue(ErrorMessageProperty);
        set => SetValue(ErrorMessageProperty, value);
    }

    public WidgetChrome Chrome
    {
        get => GetValue(ChromeProperty);
        set => SetValue(ChromeProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == StatusProperty)
        {
            PseudoClasses.Set(":error", Status == WidgetStatus.Error);
            PseudoClasses.Set(":stale", Status == WidgetStatus.Stale);
            PseudoClasses.Set(":loading", Status == WidgetStatus.Loading);
        }
        else if (change.Property == ChromeProperty)
        {
            PseudoClasses.Set(":bare", Chrome == WidgetChrome.None);
        }
    }

    private void OnTapped(object? sender, TappedEventArgs e)
    {
        if (Content is WidgetViewModel vm && vm.Status != WidgetStatus.Error)
        {
            vm.OnTap(e.GetPosition(this));
            e.Handled = true;
        }
    }

    private void OnHolding(object? sender, HoldingRoutedEventArgs e)
    {
        if (e.HoldingState == HoldingState.Started && Content is WidgetViewModel vm)
        {
            vm.OnLongPress(_pressPosition);
            e.Handled = true;
        }
    }
}
