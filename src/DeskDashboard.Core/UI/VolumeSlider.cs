using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace DeskDashboard.Core.UI;

/// <summary>
/// The volume row's slider (plan/design/02-components.md § Volume row): a 12 px track in <c>Surface3Brush</c>, the fill
/// in the target PC's accent (or <c>Text3Brush</c> when muted), a 36 px thumb. The hit area is the whole 56 px row:
/// pressing anywhere jumps the thumb there and dragging follows the finger. It opts out of page swiping.
/// <see cref="Dragged"/> fires on every change and once more with <c>final</c> on release.
/// </summary>
public sealed class VolumeSlider : Control
{
    public static readonly StyledProperty<int> ValueProperty = AvaloniaProperty.Register<VolumeSlider, int>(nameof(Value));
    public static readonly StyledProperty<bool> MutedProperty = AvaloniaProperty.Register<VolumeSlider, bool>(nameof(Muted));
    public static readonly StyledProperty<IBrush?> FillProperty = AvaloniaProperty.Register<VolumeSlider, IBrush?>(nameof(Fill));

    public static readonly StyledProperty<IBrush?> TrackProperty = AvaloniaProperty.Register<VolumeSlider, IBrush?>(nameof(Track));
    public static readonly StyledProperty<IBrush?> MutedFillProperty = AvaloniaProperty.Register<VolumeSlider, IBrush?>(nameof(MutedFill));
    public static readonly StyledProperty<IBrush?> ThumbProperty = AvaloniaProperty.Register<VolumeSlider, IBrush?>(nameof(ThumbBrush));

    private const double TrackHeight = 12, Thumb = 36;
    private bool _dragging;

    static VolumeSlider() => AffectsRender<VolumeSlider>(ValueProperty, MutedProperty, FillProperty, TrackProperty, MutedFillProperty, ThumbProperty);

    public VolumeSlider()
    {
        Height = 56;
        Swipe.SetNoSwipe(this, true);
        Bind(TrackProperty, this.GetResourceObservable("Surface3Brush"));
        Bind(MutedFillProperty, this.GetResourceObservable("Text3Brush"));
        Bind(ThumbProperty, this.GetResourceObservable("TextBrush"));
    }

    public IBrush? Track { get => GetValue(TrackProperty); set => SetValue(TrackProperty, value); }
    public IBrush? MutedFill { get => GetValue(MutedFillProperty); set => SetValue(MutedFillProperty, value); }
    public IBrush? ThumbBrush { get => GetValue(ThumbProperty); set => SetValue(ThumbProperty, value); }

    public int Value { get => GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public bool Muted { get => GetValue(MutedProperty); set => SetValue(MutedProperty, value); }
    public IBrush? Fill { get => GetValue(FillProperty); set => SetValue(FillProperty, value); }

    /// <summary>(value, final): every change while dragging, then the release.</summary>
    public event Action<int, bool>? Dragged;

    public bool IsDragging => _dragging;

    public override void Render(DrawingContext context)
    {
        var w = Bounds.Width;
        var mid = Bounds.Height / 2;
        var usable = Math.Max(0, w - Thumb);
        var x = Thumb / 2 + usable * Math.Clamp(Value, 0, 100) / 100.0;
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size)); // the whole row is the hit area
        context.DrawRectangle(Track, null, new RoundedRect(new Rect(0, mid - TrackHeight / 2, w, TrackHeight), TrackHeight / 2));
        context.DrawRectangle(Muted ? MutedFill : Fill, null, new RoundedRect(new Rect(0, mid - TrackHeight / 2, x, TrackHeight), TrackHeight / 2));
        context.DrawEllipse(ThumbBrush, null, new Point(x, mid), Thumb / 2, Thumb / 2);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!IsEnabled) return;
        _dragging = true;
        e.Pointer.Capture(this);
        Move(e.GetPosition(this).X, final: false);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_dragging) Move(e.GetPosition(this).X, final: false);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (!_dragging) return;
        _dragging = false;
        e.Pointer.Capture(null);
        Move(e.GetPosition(this).X, final: true);
        e.Handled = true;
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (!_dragging) return;
        _dragging = false;
        Dragged?.Invoke(Value, true);
    }

    /// <summary>The value under x (0–100).</summary>
    public int ValueAt(double x)
    {
        var usable = Math.Max(1, Bounds.Width - Thumb);
        return (int)Math.Round(Math.Clamp((x - Thumb / 2) / usable, 0, 1) * 100);
    }

    private void Move(double x, bool final)
    {
        var v = ValueAt(x);
        var changed = v != Value;
        Value = v;
        if (changed || final) Dragged?.Invoke(v, final);
    }
}
