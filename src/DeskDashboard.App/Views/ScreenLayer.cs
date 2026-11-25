using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using DeskDashboard.App.Screen;
using DeskDashboard.Core.Screen;
using DeskDashboard.Core.UI;
using Microsoft.Extensions.Options;

namespace DeskDashboard.App.Views;

/// <summary>
/// The top layer (plan/04-widgets.md § Screen power; design/03 § Timings): the "Screen off in N s" status toast for
/// the end of the grace period, the black overlay (desktop, or DPMS failed), and, while the screen is off, a
/// transparent catcher over everything, so the tap that wakes the screen reaches nothing else.
/// </summary>
public sealed class ScreenLayer : Panel
{
    private readonly Border _black = new() { Background = Brushes.Black, IsVisible = false, IsHitTestVisible = false };
    private readonly Border _catcher = new() { Background = Brushes.Transparent, IsVisible = false };
    // Shown for one frame after a wake: a full-screen change, so the whole panel is redrawn and flipped.
    private readonly Border _repaint = new() { Background = Brushes.Black, Opacity = 0.01, IsVisible = false, IsHitTestVisible = false };
    private readonly Border _toast;
    private readonly TextBlock _toastText = new() { FontSize = 16, FontWeight = (FontWeight)550, VerticalAlignment = VerticalAlignment.Center };
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromSeconds(1) };
    private ScreenPowerService? _service;
    private ScreenBlackout? _blackout;

    public ScreenLayer()
    {
        _tick.Tick += (_, _) => UpdateToast();
        // Swallow everything that lands on the catcher: the press that woke the screen, its release and its tap.
        _catcher.PointerPressed += (_, e) => e.Handled = true;
        _catcher.PointerReleased += (_, e) => e.Handled = true;
        _catcher.Tapped += (_, e) => e.Handled = true;

        var icon = new LineIcon { Width = 20, Height = 20, VerticalAlignment = VerticalAlignment.Center };
        icon.Bind(LineIcon.DataProperty, this.GetResourceObservable("IconPower"));
        icon.Bind(LineIcon.ForegroundProperty, this.GetResourceObservable("Text2Brush"));
        _toast = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 18, 0, 0),
            Padding = new Thickness(16, 10, 20, 10),
            CornerRadius = new CornerRadius(999),
            BorderThickness = new Thickness(1),
            BoxShadow = BoxShadows.Parse("0 8 24 0 #90000000"),
            IsHitTestVisible = false,
            Opacity = 0,
            Transitions = [new Avalonia.Animation.DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(160) }],
            Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { icon, _toastText } },
        };
        _toast.Bind(Border.BackgroundProperty, this.GetResourceObservable("Surface3Brush"));
        _toast.Bind(Border.BorderBrushProperty, this.GetResourceObservable("BorderBrush"));

        Children.Add(_toast);
        Children.Add(_black);
        Children.Add(_repaint);
        Children.Add(_catcher);
    }

    /// <summary>For the log (MainView sets it).</summary>
    public Action<string>? Log { get; set; }

    /// <summary>Releases Avalonia's render thread from a page flip lost while DPMS was off (see <see cref="Dpms.KickFlip"/>).</summary>
    public Func<(bool Ok, string Message)>? KickFlip { get; set; }

    /// <summary>Last resort when rendering stays stuck after a wake: restart the app.</summary>
    public Action? RenderingStuck { get; set; }

    private void OnWoke(object? sender, EventArgs e) => CheckRendering(0);

    /// <summary>
    /// After DPMS comes back on: is the render loop alive? An animation frame only arrives if it is. If none comes,
    /// kick the lost page flip, and check again; if it's still stuck, restart. When it's alive, repaint everything,
    /// so a frame drawn while the panel was dark (and never shown) can't leave the old picture on screen.
    /// </summary>
    private void CheckRendering(int attempt)
    {
        if (TopLevel.GetTopLevel(this) is not { } top) return;
        var alive = false;
        top.RequestAnimationFrame(_ =>
        {
            alive = true;
            _repaint.IsVisible = true;
            top.RequestAnimationFrame(_ => _repaint.IsVisible = false);
        });
        DispatcherTimer.RunOnce(() =>
        {
            if (alive) return;
            if (attempt == 0)
            {
                var (ok, message) = KickFlip?.Invoke() ?? (false, "no kick available");
                Log?.Invoke($"Rendering stuck after the screen woke; {message}");
                CheckRendering(1);
            }
            else
            {
                Log?.Invoke("Rendering still stuck after the kick: restarting the app");
                RenderingStuck?.Invoke();
            }
        }, TimeSpan.FromMilliseconds(600));
    }

    public IOptionsMonitor<ScreenOptions>? Options { get; set; }

    /// <summary>Called on the UI thread when the screen turns off (MainView closes overlays and goes Home).</summary>
    public Action? TurnedOff { get; set; }

    public ScreenPowerService? Service
    {
        get => _service;
        set
        {
            if (_service is not null) _service.Changed -= OnChanged;
            _service = value;
            if (_service is not null) _service.Changed += OnChanged;
            Apply();
        }
    }

    public ScreenBlackout? Blackout
    {
        get => _blackout;
        set
        {
            if (_blackout is not null) { _blackout.Changed -= OnBlackout; _blackout.Woke -= OnWoke; }
            _blackout = value;
            if (_blackout is not null) { _blackout.Changed += OnBlackout; _blackout.Woke += OnWoke; }
            _black.IsVisible = _blackout?.IsBlack == true;
        }
    }

    private void OnBlackout(object? sender, bool black) => Dispatcher.UIThread.Post(() => _black.IsVisible = black);

    private void OnChanged(object? sender, ScreenStatus e) => Dispatcher.UIThread.Post(Apply);

    private void Apply()
    {
        var status = _service?.Current;
        var off = status is { IsOn: false };
        if (off && !_catcher.IsVisible) TurnedOff?.Invoke();
        _catcher.IsVisible = off;
        if (status?.State == ScreenState.Grace) _tick.Start(); else _tick.Stop();
        UpdateToast();
    }

    private void UpdateToast()
    {
        var status = _service?.Current;
        var window = Options?.CurrentValue.CountdownSeconds ?? 45;
        var left = status is { State: ScreenState.Grace, OffAt: { } at } ? (int)Math.Ceiling((at - DateTimeOffset.UtcNow).TotalSeconds) : -1;
        var show = left > 0 && left <= window;
        if (show) _toastText.Text = $"Screen off in {left} s";
        _toast.Opacity = show ? 1 : 0;
    }
}
