using Avalonia;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Rendering.Composition;
using Avalonia.Threading;
using DeskDashboard.Core.ContextPanels;
using DeskDashboard.Core.Integrations;
using DeskDashboard.Core.Kvm;
using DeskDashboard.Core.PcControl;
using DeskDashboard.Core.UI;
using DeskDashboard.Widgets.Slack;
using Microsoft.Extensions.Options;

namespace DeskDashboard.App.Views;

/// <summary>
/// The Slack arrival banner (plan/12-slack.md § On the panel; design/02 § Slack item and banner): 64 px, from x = 424 to
/// the right edge (never over the clock), drops in from the top in 250 ms, stays <see cref="SlackDisplayOptions.BannerSeconds"/>,
/// goes back up. A burst replaces the content and adds "+N more"; it never stacks. Only DMs and mentions (or DMs only),
/// never while a context panel is showing (it would cover the meeting buttons), not in night mode or with the screen
/// off, and not when turned off in the admin site. Tap: the Slack feed.
/// </summary>
public sealed class SlackBanner : Panel
{
    public const double Left = 424;
    public const double Inset = 12;
    public const double BannerHeight = 64;

    private readonly Border _card;
    private readonly TextBlock _pc = new() { FontSize = 13, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _sender = new() { FontSize = 17, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 300 };
    private readonly TextBlock _conversation = new() { FontSize = 15, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 260 };
    private readonly TextBlock _preview = new() { FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _more = new() { FontSize = 14, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    private readonly DispatcherTimer _hide = new();
    private SlackState? _slack;
    private bool _shown;
    private int _burst;

    public SlackBanner()
    {
        ClipToBounds = true;
        _hide.Tick += (_, _) => Hide();
        _conversation.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("Text2Brush"));
        _preview.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("Text2Brush"));
        _more.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("Text2Brush"));
        var icon = new LineIcon { Width = 22, Height = 22, VerticalAlignment = VerticalAlignment.Center };
        icon.Bind(LineIcon.DataProperty, this.GetResourceObservable("IconChat"));
        icon.Bind(LineIcon.ForegroundProperty, this.GetResourceObservable("TextBrush"));
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto"), ColumnSpacing = 14 };
        grid.Children.Add(icon);
        var pcChip = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(8, 2), VerticalAlignment = VerticalAlignment.Center, Child = _pc };
        pcChip.Bind(Border.BackgroundProperty, this.GetResourceObservable("Surface2Brush"));
        Grid.SetColumn(pcChip, 1);
        grid.Children.Add(pcChip);
        var text = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Children = { new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _sender, _conversation } }, _preview },
        };
        Grid.SetColumn(text, 2);
        grid.Children.Add(text);
        Grid.SetColumn(_more, 3);
        grid.Children.Add(_more);
        _card = new Border
        {
            Height = BannerHeight,
            CornerRadius = new CornerRadius(16),
            BorderThickness = new Thickness(4, 0, 0, 0),
            Padding = new Thickness(16, 0, 20, 0),
            BoxShadow = BoxShadows.Parse("0 12 32 0 #B0000000"),
            Child = grid,
            IsHitTestVisible = false,
        };
        _card.Bind(Border.BackgroundProperty, this.GetResourceObservable("Surface3Brush"));
        _card.Tapped += (_, e) => { OpenFeed?.Invoke(); Hide(); e.Handled = true; };
        Children.Add(_card);
    }

    public IOptionsMonitor<IntegrationOptions>? Options { get; set; }
    public ContextPanelViewModel? ContextPanel { get; set; }
    public IKvmState? Kvm { get; set; }
    public DeskDashboard.Core.Screen.NightModeService? Night { get; set; }
    public DeskDashboard.Core.Screen.ScreenPowerService? Screen { get; set; }

    /// <summary>A tap on the banner (MainView opens the feed overlay).</summary>
    public Action? OpenFeed { get; set; }

    public SlackState? Slack
    {
        get => _slack;
        set
        {
            if (_slack is not null) _slack.Arrived -= OnArrived;
            _slack = value;
            if (_slack is not null) _slack.Arrived += OnArrived;
        }
    }

    private void OnArrived(object? sender, SlackItem item) => Dispatcher.UIThread.Post(() => Show(item));

    private void Show(SlackItem item)
    {
        var o = Options?.CurrentValue.Slack ?? new SlackDisplayOptions();
        var quiet = Night?.IsNight == true || Screen?.Current.IsOn == false;
        if (!o.ShouldBanner(item, ContextPanel?.IsShown == true, quiet)) return;
        var machine = Kvm?.Current.Machines.FirstOrDefault(m => string.Equals(m.Id, item.MachineId, StringComparison.OrdinalIgnoreCase));
        var home = machine is null ? !item.MachineId.Equals("work", StringComparison.OrdinalIgnoreCase) : machine.Port != 2;
        var accent = this.TryFindResource(home ? "HomeBrush" : "WorkBrush", ActualThemeVariant, out var b) ? b as IBrush : null;
        _card.BorderBrush = accent;
        _pc.Foreground = accent;
        _pc.Text = machine?.DisplayName ?? item.MachineId;
        var n = item.Notification;
        _sender.Text = n.Sender.Length > 0 ? n.Sender : n.Conversation;
        _conversation.Text = n.Sender.Length > 0 ? n.Conversation : n.Workspace;
        _preview.Text = n.Preview switch { null => $"Preview off on {_pc.Text}", "" => "No message text in Slack's notification", var p => p };
        _burst = _shown ? _burst + 1 : 0;
        _more.Text = _burst > 0 ? $"+{_burst} more" : "";
        _shown = true;
        _card.IsHitTestVisible = true;
        Slide(true);
        _hide.Interval = TimeSpan.FromSeconds(Math.Clamp(o.BannerSeconds, 2, 30));
        _hide.Stop();
        _hide.Start();
    }

    public void Hide()
    {
        _hide.Stop();
        if (!_shown) return;
        _shown = false;
        _burst = 0;
        _card.IsHitTestVisible = false;
        Slide(true);
    }

    private void Slide(bool animate)
    {
        if (ElementComposition.GetElementVisual(_card) is { } visual)
        {
            if (animate)
            {
                var offset = visual.Compositor.CreateVector3DKeyFrameAnimation();
                offset.Target = "Offset";
                offset.InsertExpressionKeyFrame(1f, "this.FinalValue", new SplineEasing(0.2, 0.8, 0.2, 1));
                offset.Duration = TimeSpan.FromMilliseconds(_shown ? 250 : 200);
                var collection = visual.Compositor.CreateImplicitAnimationCollection();
                collection["Offset"] = offset;
                visual.ImplicitAnimations = collection;
            }
            else
            {
                visual.ImplicitAnimations = null;
            }
        }
        InvalidateArrange();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        _card.Measure(new Size(Math.Max(0, availableSize.Width - Left - Inset), BannerHeight));
        return availableSize;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var y = _shown ? Inset : -BannerHeight - 40; // parked above the top edge, shadow included
        _card.Arrange(new Rect(Left, y, Math.Max(0, finalSize.Width - Left - Inset), BannerHeight));
        return finalSize;
    }
}
