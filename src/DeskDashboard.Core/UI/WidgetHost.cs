using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using DeskDashboard.Core.Widgets;

namespace DeskDashboard.Core.UI;

/// <summary>
/// Wraps every widget instance: the card chrome, the loading/stale/error states, and tap/long-press routing to the
/// view model (plan/design/02-components.md § WidgetHost). Its template is in Styles/WidgetHost.axaml.
/// Pseudo-classes: <c>:loading</c>, <c>:loadingshown</c> (still loading after 1 s), <c>:stale</c>, <c>:error</c>, <c>:bare</c>.
/// </summary>
public class WidgetHost : ContentControl
{
    internal static readonly TimeSpan LoadingCaptionDelay = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan StaleTextRefresh = TimeSpan.FromSeconds(30);

    /// <summary>How long a press must be held to count as a long-press (WidgetViewModel.OnLongPress).</summary>
    public static readonly TimeSpan LongPressDuration = TimeSpan.FromMilliseconds(600);

    /// <summary>A press that moves further than this (px) is a drag, not a long-press.</summary>
    internal const double LongPressSlop = 10;

    private Point _pressPosition;
    private DispatcherTimer? _longPressTimer;
    private bool _longPressFired;
    private IDisposable? _loadingTimer;
    private DispatcherTimer? _staleTimer;

    /// <summary>Clock for "Updated N min ago". Tests replace it.</summary>
    public TimeProvider Time { get; set; } = TimeProvider.System;

    /// <summary>Bubbles up when a widget with a detail view is tapped; the app opens the detail in the overlay.</summary>
    public static readonly RoutedEvent<DetailRequestedEventArgs> DetailRequestedEvent =
        RoutedEvent.Register<WidgetHost, DetailRequestedEventArgs>("DetailRequested", RoutingStrategies.Bubble);

    public static readonly StyledProperty<WidgetStatus> StatusProperty =
        AvaloniaProperty.Register<WidgetHost, WidgetStatus>(nameof(Status));

    public static readonly StyledProperty<string?> ErrorMessageProperty =
        AvaloniaProperty.Register<WidgetHost, string?>(nameof(ErrorMessage));

    public static readonly StyledProperty<WidgetChrome> ChromeProperty =
        AvaloniaProperty.Register<WidgetHost, WidgetChrome>(nameof(Chrome));

    public static readonly StyledProperty<string?> ErrorTitleProperty =
        AvaloniaProperty.Register<WidgetHost, string?>(nameof(ErrorTitle));

    public static readonly StyledProperty<string?> LoadingCaptionProperty =
        AvaloniaProperty.Register<WidgetHost, string?>(nameof(LoadingCaption));

    public static readonly StyledProperty<DateTimeOffset?> LastUpdatedProperty =
        AvaloniaProperty.Register<WidgetHost, DateTimeOffset?>(nameof(LastUpdated));

    public static readonly DirectProperty<WidgetHost, string?> StaleTextProperty =
        AvaloniaProperty.RegisterDirect<WidgetHost, string?>(nameof(StaleText), o => o.StaleText);

    private string? _staleText;

    public WidgetHost()
    {
        // Long-press is detected here rather than with Avalonia's Holding gesture: Holding checks its mouse switch on
        // the element under the pointer (a TextBlock, say), so it never fired with a mouse, and its timing differs
        // between touch and mouse. This timer behaves the same for both.
        Tapped += OnTapped;
        AddHandler(PointerPressedEvent, OnPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerMovedEvent, OnMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerReleasedEvent, (_, _) => CancelLongPress(), RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerCaptureLostEvent, (_, _) => CancelLongPress(), RoutingStrategies.Tunnel, handledEventsToo: true);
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

    public string? ErrorTitle
    {
        get => GetValue(ErrorTitleProperty);
        set => SetValue(ErrorTitleProperty, value);
    }

    public string? LoadingCaption
    {
        get => GetValue(LoadingCaptionProperty);
        set => SetValue(LoadingCaptionProperty, value);
    }

    public DateTimeOffset? LastUpdated
    {
        get => GetValue(LastUpdatedProperty);
        set => SetValue(LastUpdatedProperty, value);
    }

    /// <summary>"Updated 47 min ago", shown in the stale badge.</summary>
    public string? StaleText
    {
        get => _staleText;
        private set => SetAndRaise(StaleTextProperty, ref _staleText, value);
    }

    /// <summary>"Updated just now", "Updated 47 min ago", "Updated 3 h ago", "Updated 2 days ago".</summary>
    public static string? FormatAge(DateTimeOffset? lastUpdated, DateTimeOffset now)
    {
        if (lastUpdated is not { } at) return null;
        var age = now - at;
        if (age < TimeSpan.FromMinutes(1)) return "Updated just now";
        if (age < TimeSpan.FromHours(1)) return $"Updated {(int)age.TotalMinutes} min ago";
        if (age < TimeSpan.FromDays(1)) return $"Updated {(int)age.TotalHours} h ago";
        var days = (int)age.TotalDays;
        return days == 1 ? "Updated 1 day ago" : $"Updated {days} days ago";
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == StatusProperty)
        {
            PseudoClasses.Set(":error", Status == WidgetStatus.Error);
            PseudoClasses.Set(":stale", Status == WidgetStatus.Stale);
            PseudoClasses.Set(":loading", Status == WidgetStatus.Loading);
            UpdateLoadingTimer();
            UpdateStaleTimer();
        }
        else if (change.Property == LastUpdatedProperty)
        {
            StaleText = FormatAge(LastUpdated, Time.GetUtcNow());
        }
        else if (change.Property == ChromeProperty)
        {
            PseudoClasses.Set(":bare", Chrome == WidgetChrome.None);
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        UpdateLoadingTimer();
        UpdateStaleTimer();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _loadingTimer?.Dispose();
        _staleTimer?.Stop();
    }

    /// <summary>The loading caption only appears if loading takes longer than 1 s (no flash on fast loads).</summary>
    private void UpdateLoadingTimer()
    {
        _loadingTimer?.Dispose();
        _loadingTimer = null;
        PseudoClasses.Set(":loadingshown", false);
        if (Status != WidgetStatus.Loading || !IsAttachedToVisualTree()) return;
        _loadingTimer = DispatcherTimer.RunOnce(() => PseudoClasses.Set(":loadingshown", Status == WidgetStatus.Loading), LoadingCaptionDelay);
    }

    private void UpdateStaleTimer()
    {
        StaleText = FormatAge(LastUpdated, Time.GetUtcNow());
        _staleTimer?.Stop();
        _staleTimer = null;
        if (Status != WidgetStatus.Stale || !IsAttachedToVisualTree()) return;
        _staleTimer = new DispatcherTimer(StaleTextRefresh, DispatcherPriority.Background,
            (_, _) => StaleText = FormatAge(LastUpdated, Time.GetUtcNow()));
        _staleTimer.Start();
    }

    private bool IsAttachedToVisualTree() => TopLevel.GetTopLevel(this) is not null;

    private void OnPressed(object? sender, PointerPressedEventArgs e)
    {
        _pressPosition = e.GetPosition(this);
        _longPressFired = false;
        CancelLongPress();
        _longPressTimer = new DispatcherTimer { Interval = LongPressDuration };
        _longPressTimer.Tick += (_, _) =>
        {
            CancelLongPress();
            if (Content is not WidgetViewModel vm) return;
            _longPressFired = true; // the release that follows must not also count as a tap
            vm.OnLongPress(_pressPosition);
        };
        _longPressTimer.Start();
    }

    private void OnMoved(object? sender, PointerEventArgs e)
    {
        if (_longPressTimer is null) return;
        var p = e.GetPosition(this);
        if (Math.Abs(p.X - _pressPosition.X) > LongPressSlop || Math.Abs(p.Y - _pressPosition.Y) > LongPressSlop)
            CancelLongPress();
    }

    private void CancelLongPress()
    {
        _longPressTimer?.Stop();
        _longPressTimer = null;
    }

    private void OnTapped(object? sender, TappedEventArgs e)
    {
        if (_longPressFired)
        {
            _longPressFired = false;
            e.Handled = true;
            return;
        }
        if (Content is WidgetViewModel vm && vm.Status != WidgetStatus.Error)
        {
            vm.OnTap(e.GetPosition(this));
            if (vm.HasDetailView)
                RaiseEvent(new DetailRequestedEventArgs(DetailRequestedEvent, vm));
            e.Handled = true;
        }
    }
}

public sealed class DetailRequestedEventArgs(RoutedEvent routedEvent, WidgetViewModel widget) : RoutedEventArgs(routedEvent)
{
    /// <summary>The tapped widget. Its <see cref="WidgetViewModel.CreateDetailViewModel"/> makes the overlay content.</summary>
    public WidgetViewModel Widget { get; } = widget;
}
