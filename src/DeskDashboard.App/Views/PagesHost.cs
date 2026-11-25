using System.Collections.Specialized;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Avalonia.Rendering.Composition;
using Avalonia.Rendering.Composition.Animations;
using DeskDashboard.Core.Layout;

namespace DeskDashboard.App.Views;

/// <summary>
/// The pages layer (plan/design/03-screens-and-flows.md): every page side by side in a strip, placed by layout and
/// slid by a compositor implicit animation on its Offset (render thread: ~65 fps on the Pi, where a UI-thread
/// transition managed ~40). A horizontal drag over 16 px (mostly sideways)
/// takes the pointer, so the widget under it gets no tap or long-press; releasing past 60 px goes to the next or
/// previous page with the design's 300 ms ease, otherwise it springs back. The ends give a little and spring back.
/// </summary>
public sealed class PagesHost : Panel
{
    public const double StartDrag = 16;
    public const double TurnPage = 60;
    public static readonly TimeSpan SlideDuration = TimeSpan.FromMilliseconds(300);

    public static readonly StyledProperty<DashboardViewModel?> DashboardProperty =
        AvaloniaProperty.Register<PagesHost, DashboardViewModel?>(nameof(Dashboard));

    private readonly StackPanel _strip = new() { Orientation = Orientation.Horizontal };
    private ImplicitAnimationCollection? _slide;
    private double _x;
    private Point _pressAt;
    private bool _tracking;
    private bool _dragging;
    private IPointer? _pointer;

    public PagesHost()
    {
        ClipToBounds = true;
        Children.Add(_strip);

        AddHandler(PointerPressedEvent, OnPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerMovedEvent, OnMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerReleasedEvent, OnReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerCaptureLostEvent, (_, _) => { if (_dragging) Settle(0); }, RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    public DashboardViewModel? Dashboard
    {
        get => GetValue(DashboardProperty);
        set => SetValue(DashboardProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != DashboardProperty) return;
        if (change.OldValue is DashboardViewModel old)
        {
            old.Pages.CollectionChanged -= OnPagesChanged;
            old.PropertyChanged -= OnDashboardChanged;
        }
        if (change.NewValue is DashboardViewModel vm)
        {
            vm.Pages.CollectionChanged += OnPagesChanged;
            vm.PropertyChanged += OnDashboardChanged;
        }
        Rebuild();
    }

    // Changes can arrive off the UI thread: on shutdown the host disposes the dashboard (clearing its pages) after
    // the UI has closed, and touching the controls from there aborted the process. Off-thread changes are posted;
    // once the dispatcher has stopped, they're simply dropped.
    private void OnPagesChanged(object? sender, NotifyCollectionChangedEventArgs e) => OnUi(Rebuild);

    private void OnDashboardChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DashboardViewModel.CurrentIndex)) OnUi(() => { if (!_dragging) Snap(animate: true); });
    }

    private static void OnUi(Action action)
    {
        if (Avalonia.Threading.Dispatcher.UIThread.CheckAccess()) action();
        else Avalonia.Threading.Dispatcher.UIThread.Post(action);
    }

    private void Rebuild()
    {
        _strip.Children.Clear();
        foreach (var page in Dashboard?.Pages ?? [])
            _strip.Children.Add(new PageView { Page = page, Margin = new Thickness(PageView.Gutter) });
        SizePages();
        Snap(animate: false);
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        SizePages();
        Snap(animate: false);
    }

    private void SizePages()
    {
        var w = Bounds.Width;
        if (w <= 0) return;
        foreach (var child in _strip.Children)
        {
            child.Width = w - PageView.Gutter * 2;
            child.Height = Bounds.Height - PageView.Gutter * 2;
        }
    }

    private double PageX(int index) => -Math.Max(0, index) * Bounds.Width;

    /// <summary>Where slide frame counts go ("slide: 18 frames in 300 ms"), so the Pi's frame rate can be checked.</summary>
    public static Action<string>? Log { get; set; }

    /// <summary>
    /// The strip is placed by layout at <see cref="_x"/>; with <paramref name="animate"/>, a compositor implicit
    /// animation on the visual's Offset slides it there on the render thread (a UI-thread transition managed only
    /// ~40 fps on the Pi).
    /// </summary>
    private void Snap(bool animate)
    {
        MoveTo(PageX(Dashboard?.CurrentIndex ?? 0), animate);
        if (animate) CountFrames();
    }

    private void MoveTo(double x, bool animate)
    {
        if (ElementComposition.GetElementVisual(_strip) is { } visual)
            visual.ImplicitAnimations = animate ? Slide(visual.Compositor) : null;
        _x = x;
        InvalidateArrange();
    }

    private ImplicitAnimationCollection Slide(Compositor compositor)
    {
        if (_slide is not null) return _slide;
        var offset = compositor.CreateVector3DKeyFrameAnimation();
        offset.Target = "Offset";
        offset.InsertExpressionKeyFrame(1f, "this.FinalValue", new SplineEasing(0.2, 0.8, 0.2, 1));
        offset.Duration = SlideDuration;
        _slide = compositor.CreateImplicitAnimationCollection();
        _slide["Offset"] = offset;
        return _slide;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        _strip.Arrange(new Rect(_x, 0, Math.Max(finalSize.Width, _strip.DesiredSize.Width), finalSize.Height));
        return finalSize;
    }

    /// <summary>Counts rendered frames for the slide's duration (design checklist: does it hold 60 fps on the Pi?).</summary>
    private void CountFrames()
    {
        if (Log is null || TopLevel.GetTopLevel(this) is not { } top) return;
        var frames = 0;
        var started = TimeSpan.Zero;
        void Tick(TimeSpan t)
        {
            if (frames == 0) started = t;
            frames++;
            var elapsed = t - started;
            if (elapsed < SlideDuration) top.RequestAnimationFrame(Tick);
            else Log?.Invoke($"slide: {frames} frames in {elapsed.TotalMilliseconds:0} ms ({(frames - 1) / elapsed.TotalSeconds:0} fps)");
        }
        top.RequestAnimationFrame(Tick);
    }

    // ---- Swipe ----------------------------------------------------------------------------------------------

    private void OnPressed(object? sender, PointerPressedEventArgs e)
    {
        if ((Dashboard?.Pages.Count ?? 0) < 2) return;
        // Controls that drag sideways themselves (the volume slider) opt out of page swiping.
        for (var v = e.Source as Visual; v is not null && v != this; v = v.GetVisualParent())
            if (v is Control c && DeskDashboard.Core.UI.Swipe.GetNoSwipe(c)) return;
        _pressAt = e.GetPosition(this);
        _pointer = e.Pointer;
        _tracking = true;
        _dragging = false;
    }

    private void OnMoved(object? sender, PointerEventArgs e)
    {
        if (!_tracking || e.Pointer != _pointer) return;
        var p = e.GetPosition(this);
        var dx = p.X - _pressAt.X;
        var dy = p.Y - _pressAt.Y;
        if (!_dragging)
        {
            if (Math.Abs(dx) < StartDrag) return;
            if (Math.Abs(dx) < Math.Abs(dy) * 1.5) { _tracking = false; return; } // a vertical drag: leave it to the widget
            _dragging = true;
            e.Pointer.Capture(this); // the widget under the finger loses it: no tap, no long-press
        }
        var index = Dashboard?.CurrentIndex ?? 0;
        var last = (Dashboard?.Pages.Count ?? 1) - 1;
        // Past the first or last page the strip gives a little and springs back.
        var resisted = (index == 0 && dx > 0) || (index == last && dx < 0) ? dx * 0.3 : dx;
        MoveTo(PageX(index) + resisted, animate: false);
        e.Handled = true;
    }

    private void OnReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_tracking || e.Pointer != _pointer) return;
        _tracking = false;
        if (!_dragging) return;
        var dx = e.GetPosition(this).X - _pressAt.X;
        e.Pointer.Capture(null);
        e.Handled = true;
        Settle(dx);
    }

    private void Settle(double dx)
    {
        _dragging = false;
        _tracking = false;
        if (Dashboard is not { } vm) return;
        var target = vm.CurrentIndex + (dx <= -TurnPage ? 1 : dx >= TurnPage ? -1 : 0);
        target = Math.Clamp(target, 0, vm.Pages.Count - 1);
        if (target != vm.CurrentIndex) vm.GoTo(target); // CurrentIndex changes → Snap(animate) via OnDashboardChanged
        else Snap(animate: true);
    }
}

/// <summary>
/// Page dots (plan/design/02-components.md § Page dots): bottom centre, 6 px dots in <c>Text3Brush</c>, the current page
/// a 16 × 6 pill in <c>Text2Brush</c>. Tapping them goes to the next page (a fallback for swiping). The dots are tiny,
/// so the tap area around them is about 24 px tall, mostly in the bottom gutter.
/// </summary>
public sealed class PageDots : Border
{
    public static readonly StyledProperty<int> CountProperty = AvaloniaProperty.Register<PageDots, int>(nameof(Count));
    public static readonly StyledProperty<int> CurrentProperty = AvaloniaProperty.Register<PageDots, int>(nameof(Current));

    private readonly StackPanel _dots = new() { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Bottom };

    public PageDots()
    {
        HorizontalAlignment = HorizontalAlignment.Center;
        VerticalAlignment = VerticalAlignment.Bottom;
        Padding = new Thickness(24, 15, 24, 3);
        Background = Brushes.Transparent; // hit-testable around the dots
        Child = _dots;
    }

    public int Count { get => GetValue(CountProperty); set => SetValue(CountProperty, value); }
    public int Current { get => GetValue(CurrentProperty); set => SetValue(CurrentProperty, value); }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == CountProperty || change.Property == CurrentProperty) Rebuild();
    }

    private void Rebuild()
    {
        _dots.Children.Clear();
        IsVisible = Count > 1;
        for (var i = 0; i < Count; i++)
        {
            var current = i == Current;
            var dot = new Border { Width = current ? 16 : 6, Height = 6, CornerRadius = new CornerRadius(3) };
            dot.Bind(Border.BackgroundProperty, this.GetResourceObservable(current ? "Text2Brush" : "Text3Brush"));
            _dots.Children.Add(dot);
        }
    }
}
