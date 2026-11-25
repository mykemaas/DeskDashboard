using System.ComponentModel;
using Avalonia;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Rendering.Composition;
using Avalonia.Rendering.Composition.Animations;
using DeskDashboard.Core.ContextPanels;
using DeskDashboard.Core.UI;

namespace DeskDashboard.App.Views;

/// <summary>
/// The context layer (plan/design/03-screens-and-flows.md § Layers; design/02 § Context panel): the panel, placed by
/// its width setting (Wide: everything but the clock; Half; Full), and the 44 × 168 edge tab when minimised. Both are
/// placed by layout and slid by a compositor implicit animation on their Offset (as the page slide: render thread, full
/// frame rate on the Pi). Swipes on the panel: right turns back a page, or dismisses it on the first page; left turns
/// to the next page. A drag over 16 px takes the pointer, so the tile under the finger isn't tapped.
/// </summary>
public sealed class ContextLayer : Panel
{
    public const double Inset = 12;
    public const double WideLeft = 424;
    public const double TabWidth = 44;
    public const double TabHeight = 168;
    public const double StartDrag = 16;
    public const double Swipe = 60;
    public static readonly TimeSpan SlideDuration = TimeSpan.FromMilliseconds(250);

    public static readonly StyledProperty<ContextPanelViewModel?> PanelProperty =
        AvaloniaProperty.Register<ContextLayer, ContextPanelViewModel?>(nameof(Panel));

    private readonly Border _sheet;
    private readonly Border _tab;
    private readonly TextBlock _tabName;
    private ImplicitAnimationCollection? _slide;
    private Point _pressAt;
    private bool _tracking;
    private bool _dragging;
    private double _dragX;
    private IPointer? _pointer;

    public ContextLayer()
    {
        ClipToBounds = true;
        _sheet = new Border
        {
            CornerRadius = new CornerRadius(20),
            BorderThickness = new Thickness(4, 0, 0, 0),
            Padding = new Thickness(16, 14, 16, 16),
            BoxShadow = BoxShadows.Parse("-24 0 48 0 #99000000"),
            // A local null: until Panel is set, don't inherit MainView's DashboardViewModel (its bindings would fail).
            Child = new ContextPanelView { DataContext = null },
        };
        _sheet.Bind(Border.BackgroundProperty, this.GetResourceObservable("SurfaceBrush"));

        _tabName = new TextBlock { FontSize = 15, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 124, TextTrimming = TextTrimming.CharacterEllipsis };
        var chevron = new LineIcon { Width = 20, Height = 20 };
        chevron.Bind(LineIcon.DataProperty, this.GetResourceObservable("IconChevL"));
        chevron.Bind(LineIcon.ForegroundProperty, this.GetResourceObservable("TextBrush"));
        _tab = new Border
        {
            Width = TabWidth,
            Height = TabHeight,
            CornerRadius = new CornerRadius(14, 0, 0, 14),
            BorderThickness = new Thickness(4, 0, 0, 0),
            BoxShadow = BoxShadows.Parse("-12 0 24 0 #80000000"),
            Child = new StackPanel
            {
                Spacing = 8,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    chevron,
                    new LayoutTransformControl { LayoutTransform = new RotateTransform(-90), Child = _tabName, HorizontalAlignment = HorizontalAlignment.Center },
                },
            },
        };
        _tab.Bind(Border.BackgroundProperty, this.GetResourceObservable("Surface2Brush"));
        _tab.Tapped += (_, e) => { Panel?.Restore(); e.Handled = true; };

        Children.Add(_sheet);
        Children.Add(_tab);

        _sheet.AddHandler(PointerPressedEvent, OnPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        _sheet.AddHandler(PointerMovedEvent, OnMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
        _sheet.AddHandler(PointerReleasedEvent, OnReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
        _sheet.AddHandler(PointerCaptureLostEvent, (_, _) => { if (_dragging) EndDrag(); }, RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    /// <summary>The layer's view model (set by MainView from the app's services).</summary>
    public ContextPanelViewModel? Panel
    {
        get => GetValue(PanelProperty);
        set => SetValue(PanelProperty, value);
    }

    /// <summary>The layer takes no input outside the panel and the tab: the pages underneath stay usable.</summary>
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != PanelProperty) return;
        if (change.OldValue is ContextPanelViewModel old) old.PropertyChanged -= OnPanelChanged;
        if (change.NewValue is ContextPanelViewModel vm) vm.PropertyChanged += OnPanelChanged;
        _sheet.Child!.DataContext = change.NewValue;
        Update(animate: false);
    }

    /// <summary>Resources (the accent brushes) resolve only once the layer is in the tree.</summary>
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Update(animate: false);
    }

    private void OnPanelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ContextPanelViewModel.Mode) or nameof(ContextPanelViewModel.Width) or nameof(ContextPanelViewModel.HomeAccent) or nameof(ContextPanelViewModel.Name))
            Update(animate: true);
    }

    private void Update(bool animate)
    {
        var vm = Panel;
        var accent = vm?.HomeAccent != false ? "HomeBrush" : "WorkBrush";
        if (this.TryFindResource(accent, ActualThemeVariant, out var brush) && brush is IBrush b)
        {
            _sheet.BorderBrush = b;
            _tab.BorderBrush = b;
        }
        _tabName.Text = vm?.Name ?? "";
        _sheet.IsHitTestVisible = vm?.IsShown == true;
        _tab.IsHitTestVisible = vm?.IsMinimised == true;
        Animate(animate);
        InvalidateArrange();
    }

    private void Animate(bool on)
    {
        foreach (var c in new Control[] { _sheet, _tab })
            if (ElementComposition.GetElementVisual(c) is { } visual)
                visual.ImplicitAnimations = on ? Slide(visual.Compositor) : null;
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

    /// <summary>Where the panel sits when shown (design/02 § Context panel: top and bottom 12, right 12).</summary>
    public static Rect SheetRect(Size size, ContextPanelWidth width)
    {
        var left = width switch
        {
            ContextPanelWidth.Full => Inset,
            ContextPanelWidth.Half => size.Width / 2,
            _ => WideLeft,
        };
        return new Rect(left, Inset, Math.Max(0, size.Width - Inset - left), Math.Max(0, size.Height - Inset * 2));
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var rect = SheetRect(availableSize, Panel?.Width ?? ContextPanelWidth.Wide);
        _sheet.Measure(rect.Size);
        _tab.Measure(new Size(TabWidth, TabHeight));
        return availableSize;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var vm = Panel;
        var rect = SheetRect(finalSize, vm?.Width ?? ContextPanelWidth.Wide);
        var shown = vm?.IsShown == true;
        // Hidden or minimised: parked just off the right edge (shadow included), ready to slide in.
        var x = shown ? rect.X + Math.Max(0, _dragX) : finalSize.Width + 60;
        _sheet.Arrange(new Rect(x, rect.Y, rect.Width, rect.Height));
        var tabX = vm?.IsMinimised == true ? finalSize.Width - TabWidth : finalSize.Width + 30;
        _tab.Arrange(new Rect(tabX, (finalSize.Height - TabHeight) / 2, TabWidth, TabHeight));
        return finalSize;
    }

    // ---- Swipes on the panel ------------------------------------------------------------------------------

    private void OnPressed(object? sender, PointerPressedEventArgs e)
    {
        _pressAt = e.GetPosition(this);
        _tracking = true;
        _dragging = false;
        _pointer = e.Pointer;
    }

    private void OnMoved(object? sender, PointerEventArgs e)
    {
        if (!_tracking || e.Pointer != _pointer) return;
        var d = e.GetPosition(this) - _pressAt;
        if (!_dragging)
        {
            if (Math.Abs(d.X) < StartDrag || Math.Abs(d.X) < Math.Abs(d.Y) * 1.5) return;
            _dragging = true;
            e.Pointer.Capture(_sheet); // the tile under the finger loses its press
            Animate(false);
        }
        // Follow the finger to the right only (that's the dismiss direction); left is a page turn.
        _dragX = Panel?.PageIndex == 0 ? Math.Max(0, d.X) : 0;
        InvalidateArrange();
        e.Handled = true;
    }

    private void OnReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_tracking) return;
        _tracking = false;
        if (!_dragging) return;
        var dx = e.GetPosition(this).X - _pressAt.X;
        e.Pointer.Capture(null);
        EndDrag();
        e.Handled = true;
        var vm = Panel;
        if (vm is null) return;
        if (dx > Swipe)
        {
            if (!vm.TurnPage(-1)) vm.Dismiss();
        }
        else if (dx < -Swipe)
        {
            vm.TurnPage(1);
        }
    }

    private void EndDrag()
    {
        _dragging = false;
        _dragX = 0;
        Animate(true);
        InvalidateArrange();
    }
}
