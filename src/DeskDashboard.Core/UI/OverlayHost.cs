using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace DeskDashboard.Core.UI;

/// <summary>
/// An overlay that needs more of the 1480×320 panel than the standard sheet padding (24, 20) leaves, such as the Wi-Fi
/// sheet's keyboard. Its content must still keep clear of the close button (top right, 66 px).
/// </summary>
public interface IOverlaySheetPadding
{
    Thickness SheetPadding { get; }
}

/// <summary>
/// Draws <see cref="IOverlayService.Current"/> over the pages (plan/design/02-components.md § Overlay): a 72 % black
/// scrim (tap closes), a sheet inset 12 px with a 20 px radius, and a 56 px round close button 10 px from the
/// sheet's top-right corner. Closes after <see cref="InactivityTimeout"/> without input.
/// </summary>
public sealed class OverlayHost : Panel
{
    public static TimeSpan InactivityTimeout { get; set; } = TimeSpan.FromSeconds(30);

    private readonly Border _scrim;
    private readonly ContentControl _content;
    private readonly Border _sheet;
    private static readonly Thickness DefaultPadding = new(24, 20);
    private readonly DispatcherTimer _idle;
    private IOverlayService? _service;

    public OverlayHost()
    {
        IsVisible = false;
        _idle = new DispatcherTimer { Interval = InactivityTimeout };
        _idle.Tick += (_, _) => _service?.Close();

        _scrim = new Border();
        _scrim.Bind(Border.BackgroundProperty, this.GetResourceObservable("ScrimBrush"));
        _scrim.Tapped += (_, e) => { _service?.Close(); e.Handled = true; };

        _content = new ContentControl
        {
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
        };

        var close = new Button
        {
            Width = 56,
            Height = 56,
            CornerRadius = new CornerRadius(28),
            Padding = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 10, 10, 0),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            Content = CloseIcon(),
        };
        close.Bind(Button.BackgroundProperty, this.GetResourceObservable("Surface2Brush"));
        close.Click += (_, _) => _service?.Close();

        var sheet = _sheet = new Border
        {
            Margin = new Thickness(12),
            CornerRadius = new CornerRadius(20),
            Padding = DefaultPadding,
            ClipToBounds = true,
            Child = _content,
        };
        sheet.Bind(Border.BackgroundProperty, this.GetResourceObservable("SurfaceBrush"));

        // The sheet swallows taps so only taps on the scrim close the overlay.
        sheet.Tapped += (_, e) => e.Handled = true;

        Children.Add(_scrim);
        Children.Add(sheet);
        Children.Add(new Panel { Margin = new Thickness(12), Children = { close } });

        // Any input inside the overlay keeps it open.
        AddHandler(PointerPressedEvent, (_, _) => RestartIdle(), RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerMovedEvent, (_, _) => RestartIdle(), RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    /// <summary>The overlay service to display. Set once, by the app.</summary>
    public IOverlayService? Service
    {
        get => _service;
        set
        {
            if (_service is not null) _service.Changed -= OnChanged;
            _service = value;
            if (_service is not null) _service.Changed += OnChanged;
            OnChanged(this, EventArgs.Empty);
        }
    }

    private void OnChanged(object? sender, EventArgs e)
    {
        var current = _service?.Current;
        var wasVisible = IsVisible;
        _sheet.Padding = current is IOverlaySheetPadding p ? p.SheetPadding : DefaultPadding;
        _content.Content = current;
        if (current is null)
        {
            // Closing is instant: the panel underneath is what you want back.
            Transitions = null;
            Opacity = 1;
            IsVisible = false;
            _idle.Stop();
            return;
        }
        if (!wasVisible) FadeIn();
        RestartIdle();
    }

    /// <summary>Scrim and sheet fade in together over <c>DurationFade</c> (160 ms, design/01 § Motion). Opacity only.</summary>
    private void FadeIn()
    {
        var duration = this.TryFindResource("DurationFade", out var d) && d is TimeSpan t ? t : TimeSpan.FromMilliseconds(160);
        Transitions = null;
        Opacity = 0;
        IsVisible = true;
        Dispatcher.UIThread.Post(() =>
        {
            if (!IsVisible) return;
            Transitions = [new DoubleTransition { Property = OpacityProperty, Duration = duration, Easing = new CubicEaseOut() }];
            Opacity = 1;
        }, DispatcherPriority.Render);
    }

    private void RestartIdle()
    {
        if (!IsVisible) return;
        _idle.Interval = InactivityTimeout;
        _idle.Stop();
        _idle.Start();
    }

    private LineIcon CloseIcon()
    {
        var icon = new LineIcon { Width = 24, Height = 24 };
        icon.Bind(LineIcon.DataProperty, this.GetResourceObservable("IconClose"));
        icon.Bind(LineIcon.ForegroundProperty, this.GetResourceObservable("TextBrush"));
        return icon;
    }
}
