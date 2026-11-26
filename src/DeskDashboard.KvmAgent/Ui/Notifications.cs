using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
// WinForms (still referenced until 8.10) brings a global using System.Windows.Forms; these names mean Avalonia's here.
using Button = Avalonia.Controls.Button;
using Control = Avalonia.Controls.Control;
using HorizontalAlignment = Avalonia.Layout.HorizontalAlignment;
using Orientation = Avalonia.Layout.Orientation;
using Screen = Avalonia.Platform.Screen;

namespace DeskDashboard.KvmAgent.Ui;

public enum NoticeKind { SwitchFailed, PanelUnreachable, HotkeyTaken, UpdateReady, Updated, UpdateFailed }

/// <summary>
/// One notification (agent design § Notifications): a title, a line, and at most one action. <see cref="Action"/> is a
/// key the tray acts on: "update" (install the update), "open:settings", "open:overview", "open:about".
/// </summary>
public sealed record Notice(NoticeKind Kind, string Title, string Text, string? Action = null, string? ActionText = null, StatusTone Tone = StatusTone.Info, string? Key = null);

/// <summary>Never the same notification twice within <see cref="Quiet"/> (by kind, or kind and key, e.g. the update's version).</summary>
public sealed class NotificationGate(TimeProvider? time = null, TimeSpan? quiet = null)
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly Dictionary<string, DateTimeOffset> _shown = [];

    public TimeSpan Quiet { get; } = quiet ?? TimeSpan.FromMinutes(10);

    public bool Allow(Notice n)
    {
        var key = $"{n.Kind}|{n.Key}";
        var now = _time.GetUtcNow();
        lock (_shown)
        {
            if (_shown.TryGetValue(key, out var at) && now - at < Quiet) return false;
            _shown[key] = now;
            return true;
        }
    }
}

/// <summary>
/// The notification window: bottom-right above the tray, in the agent's look, without taking focus. It goes after 8 s
/// (not while the pointer is on it); a new notice replaces the shown one. (Windows toasts would need the agent to
/// target a Windows SDK, which adds the WinRT projection to the exe: not worth it for a handful of notices.)
/// </summary>
internal sealed class NoticeWindow : Window
{
    private readonly DispatcherTimer _hide = new() { Interval = TimeSpan.FromSeconds(8) };
    private readonly Action<string> _act;

    public NoticeWindow(Action<string> act)
    {
        _act = act;
        WindowDecorations = WindowDecorations.BorderOnly;
        CanResize = false;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Width = 380;
        SizeToContent = SizeToContent.Height;
        Title = "DeskDashboard";
        this.Bind(BackgroundProperty, this.GetResourceObservable("AgentCardBrush"));
        _hide.Tick += (_, _) => { if (!IsPointerOver) { _hide.Stop(); Hide(); } };
        SizeChanged += (_, _) => { if (IsVisible) Place(); };
    }

    public void Show(Notice n)
    {
        var accent = new Border { Width = 4, CornerRadius = new CornerRadius(2), Background = new SolidColorBrush(Ui.ToneColor(n.Tone)), Margin = new Thickness(0, 0, 12, 0) };
        var close = Ui.IconButton("Close", Glyphs.Cancel, () => { _hide.Stop(); Hide(); });
        close.VerticalAlignment = VerticalAlignment.Top;
        var text = new StackPanel
        {
            Spacing = 4,
            Children =
            {
                new TextBlock { Text = "DeskDashboard Agent", FontSize = 11, Opacity = 0.6 },
                new TextBlock { Text = n.Title, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap },
                new TextBlock { Text = n.Text, FontSize = 12, Opacity = 0.85, TextWrapping = TextWrapping.Wrap },
            },
        };
        if (n.Action is { } action)
        {
            var b = new Button { Content = n.ActionText ?? "Open", Classes = { "accent" }, Margin = new Thickness(0, 8, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
            b.Click += (_, _) => { _hide.Stop(); Hide(); _act(action); };
            text.Children.Add(b);
        }
        var dock = new DockPanel { Margin = new Thickness(14, 12, 8, 14) };
        DockPanel.SetDock(accent, Avalonia.Controls.Dock.Left);
        DockPanel.SetDock(close, Avalonia.Controls.Dock.Right);
        dock.Children.Add(accent);
        dock.Children.Add(close);
        dock.Children.Add(text);
        Content = dock;
        Place();
        if (!IsVisible) base.Show();
        Place();
        _hide.Stop();
        _hide.Start();
    }

    private void Place()
    {
        if ((Screens.Primary ?? Screens.All.FirstOrDefault()) is not Screen screen) return;
        var area = screen.WorkingArea;
        var scale = screen.Scaling;
        var size = FrameSize is { Height: > 0 } f ? f : new Avalonia.Size(Width, Bounds.Height > 0 ? Bounds.Height : 140);
        Position = new PixelPoint(area.Right - (int)Math.Ceiling(size.Width * scale) - (int)(12 * scale), area.Bottom - (int)Math.Ceiling(size.Height * scale) - (int)(12 * scale));
    }
}
