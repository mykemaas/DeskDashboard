using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using DeskDashboard.App.Theming;
using DeskDashboard.Core.Screen;

namespace DeskDashboard.App.Views;

/// <summary>
/// Switches the day and night palettes (design/01 § Night palette) with a 2 s cross-fade: a snapshot of the panel in
/// the old palette is laid on top, the theme variant is swapped underneath (brushes are DynamicResource, so nothing is
/// rebuilt), and the snapshot fades out. One bitmap is cheaper than brush transitions on every surface.
/// </summary>
public sealed class NightFade : Image
{
    public static readonly TimeSpan Duration = TimeSpan.FromSeconds(2);
    private NightModeService? _night;
    private DispatcherTimer? _cleanup;

    public NightFade()
    {
        IsHitTestVisible = false;
        IsVisible = false;
        Stretch = Avalonia.Media.Stretch.Fill;
    }

    /// <summary>The view to snapshot (the whole panel).</summary>
    public Visual? Target { get; set; }

    /// <summary>False while the screen is dark: switch without the fade.</summary>
    public Func<bool>? CanAnimate { get; set; }

    public NightModeService? Night
    {
        get => _night;
        set
        {
            if (_night is not null) _night.Changed -= OnChanged;
            _night = value;
            if (_night is not null)
            {
                _night.Changed += OnChanged;
                Apply(_night.IsNight, animate: false);
            }
        }
    }

    private void OnChanged(object? sender, NightStatus e) => Dispatcher.UIThread.Post(() => Apply(e.IsNight, animate: true));

    private void Apply(bool night, bool animate)
    {
        if (Application.Current is not { } app) return;
        var variant = night ? AppThemeVariants.Night : AppThemeVariants.Day;
        if (app.RequestedThemeVariant == variant) return;

        RenderTargetBitmap? snapshot = null;
        if (animate && CanAnimate?.Invoke() != false && Target is { Bounds: { Width: >= 1, Height: >= 1 } bounds } target)
        {
            snapshot = new RenderTargetBitmap(new PixelSize((int)bounds.Width, (int)bounds.Height), new Vector(96, 96));
            snapshot.Render(target);
        }

        app.RequestedThemeVariant = variant;
        if (snapshot is null) return;

        _cleanup?.Stop();
        (Source as IDisposable)?.Dispose();
        Transitions = null;
        Source = snapshot;
        Opacity = 1;
        IsVisible = true;
        // Next frame: fade the old palette out over the new one.
        Dispatcher.UIThread.Post(() =>
        {
            Transitions = [new DoubleTransition { Property = OpacityProperty, Duration = Duration }];
            Opacity = 0;
        }, DispatcherPriority.Render);
        _cleanup = new DispatcherTimer(Duration + TimeSpan.FromMilliseconds(200), DispatcherPriority.Background, (_, _) =>
        {
            _cleanup?.Stop();
            IsVisible = false;
            (Source as IDisposable)?.Dispose();
            Source = null;
        });
        _cleanup.Start();
    }
}
