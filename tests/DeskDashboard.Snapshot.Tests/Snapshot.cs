using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using DeskDashboard.App.Theming;
using DeskDashboard.Core.UI;
using DeskDashboard.Core.Widgets;

[assembly: AvaloniaTestApplication(typeof(DeskDashboard.Snapshot.Tests.SnapshotApp))]

namespace DeskDashboard.Snapshot.Tests;

/// <summary>The real App (its App.axaml: generated theme, icons, Fluent, ViewLocator), drawn by Skia, headless.</summary>
public static class SnapshotApp
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure(() => new DeskDashboard.App.App())
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .With(new FontManagerOptions { DefaultFamilyName = "avares://DeskDashboard.App/Assets/Fonts#Inter" });
}

/// <summary>
/// Renders a widget in its card at 320 px high, as the panel's page row does, and compares it with
/// <c>Snapshots/{name}.png</c>. Small anti-aliasing differences (other OS, other Skia build) are tolerated:
/// at most <see cref="MaxDifferentPixels"/> of the pixels may differ by more than <see cref="ChannelTolerance"/>.
/// A missing baseline, or <c>DD_UPDATE_SNAPSHOTS=1</c>, writes the baseline and fails, so new images are looked at.
/// </summary>
public static class Snapshot
{
    public const int ChannelTolerance = 48;
    public const double MaxDifferentPixels = 0.01;

    public static void Match(string name, WidgetViewModel vm, double width, bool night = false,
        WidgetChrome chrome = WidgetChrome.Card, [CallerFilePath] string caller = "")
    {
        Application.Current!.RequestedThemeVariant = night ? AppThemeVariants.Night : AppThemeVariants.Day;
        var host = new WidgetHost { Content = vm, Chrome = chrome, Status = vm.Status, LastUpdated = vm.LastUpdated };
        var window = new Window
        {
            Width = width + 24, Height = 320, SizeToContent = SizeToContent.Manual,
            Content = new Border { Padding = new Thickness(12), Child = host },
        };
        window.Bind(Window.BackgroundProperty, window.GetResourceObservable("BgBrush"));
        RenderAndCompare(name, window, caller);
    }

    /// <summary>
    /// Renders <paramref name="vm"/> as an overlay over an empty page on the full 1480×320 panel, as the app's overlay
    /// layer shows it (scrim, sheet, close button).
    /// </summary>
    public static void MatchOverlay(string name, WidgetViewModel vm, bool night = false, [CallerFilePath] string caller = "")
    {
        Application.Current!.RequestedThemeVariant = night ? AppThemeVariants.Night : AppThemeVariants.Day;
        var overlay = new OverlayService();
        overlay.Show(vm);
        var host = new OverlayHost { Service = overlay };
        var window = new Window
        {
            Width = 1480, Height = 320, SizeToContent = SizeToContent.Manual,
            Content = host,
        };
        window.Bind(Window.BackgroundProperty, window.GetResourceObservable("BgBrush"));
        // Skip the 160 ms fade-in, so the capture never lands mid-animation.
        RenderAndCompare(name, window, caller, () => { host.Transitions = null; host.Opacity = 1; });
    }

    private static void RenderAndCompare(string name, Window window, string caller, Action? settle = null)
    {
        window.Show();
        Dispatcher.UIThread.RunJobs();
        settle?.Invoke();
        for (var i = 0; i < 3; i++) { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); }
        using var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("Nothing rendered");
        window.Close();

        var dir = Path.Combine(Path.GetDirectoryName(caller)!, "Snapshots");
        Directory.CreateDirectory(dir);
        var baseline = Path.Combine(dir, $"{name}.png");
        var actual = Path.Combine(AppContext.BaseDirectory, "snapshots-actual", $"{name}.png");
        Directory.CreateDirectory(Path.GetDirectoryName(actual)!);
        frame.Save(actual, PngBitmapEncoderOptions.Default);

        if (Environment.GetEnvironmentVariable("DD_UPDATE_SNAPSHOTS") == "1" || !File.Exists(baseline))
        {
            File.Copy(actual, baseline, overwrite: true);
            Assert.Fail($"Wrote the baseline {baseline}: look at it, commit it, and run again.");
        }

        var (diff, total) = Compare(actual, baseline);
        Assert.True(diff <= total * MaxDifferentPixels,
            $"{name}: {diff} of {total} pixels differ (allowed {total * MaxDifferentPixels:0}). New render: {actual}");
    }

    private static (int Different, int Total) Compare(string a, string b)
    {
        using var x = new Bitmap(a);
        using var y = new Bitmap(b);
        if (x.PixelSize != y.PixelSize) return (int.MaxValue, 1);
        var pa = Pixels(x);
        var pb = Pixels(y);
        var different = 0;
        for (var i = 0; i < pa.Length; i += 4)
        {
            var d = Math.Max(Math.Max(Math.Abs(pa[i] - pb[i]), Math.Abs(pa[i + 1] - pb[i + 1])), Math.Abs(pa[i + 2] - pb[i + 2]));
            if (d > ChannelTolerance) different++;
        }
        return (different, pa.Length / 4);
    }

    private static byte[] Pixels(Bitmap bitmap)
    {
        var size = bitmap.PixelSize;
        var stride = size.Width * 4;
        var buffer = new byte[stride * size.Height];
        var handle = GCHandle.Alloc(buffer, GCHandleType.Pinned);
        try { bitmap.CopyPixels(new PixelRect(size), handle.AddrOfPinnedObject(), buffer.Length, stride); }
        finally { handle.Free(); }
        return buffer;
    }
}
