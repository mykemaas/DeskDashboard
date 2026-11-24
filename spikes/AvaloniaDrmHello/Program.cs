using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.LinuxFramebuffer;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;

namespace AvaloniaDrmHello;

public sealed record SpikeOptions(bool Drm, string Card, int Rotation, string Strategy, bool Fps)
{
    public static SpikeOptions Parse(string[] args)
    {
        string Value(string name, string fallback)
        {
            var i = Array.IndexOf(args, name);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : fallback;
        }

        var rotation = int.Parse(Value("--rotation", "270"));
        if (rotation is not (0 or 90 or 180 or 270))
            throw new ArgumentException("--rotation must be 0, 90, 180 or 270");
        var strategy = Value("--strategy", "backend").ToLowerInvariant();
        if (strategy is not ("backend" or "root"))
            throw new ArgumentException("--strategy must be backend or root");
        return new SpikeOptions(args.Contains("--drm"), Value("--card", "/dev/dri/by-path/platform-gpu-card"), rotation, strategy, args.Contains("--fps"));
    }
}

public static class Program
{
    public static readonly Stopwatch SinceMain = Stopwatch.StartNew();
    public static SpikeOptions Options { get; private set; } = null!;

    [STAThread]
    public static int Main(string[] args)
    {
        Options = SpikeOptions.Parse(args);
        Console.WriteLine($"AvaloniaDrmHello: {Options}");
        var builder = AppBuilder.Configure<SpikeApp>().UsePlatformDetect();

        if (!Options.Drm)
            return builder.StartWithClassicDesktopLifetime(args);

        var drm = new DrmOutputOptions { Scaling = 1.0 };
        if (Options.Strategy == "backend")
        {
            drm.Orientation = Options.Rotation switch
            {
                90 => SurfaceOrientation.Rotation90,
                180 => SurfaceOrientation.Rotation180,
                270 => SurfaceOrientation.Rotation270,
                _ => SurfaceOrientation.Rotation0,
            };
        }
        return builder.StartLinuxDrm(args, card: Options.Card, connectorsForceProbe: false, options: drm);
    }
}

public sealed class SpikeApp : Application
{
    public override void Initialize()
    {
        Styles.Add(new FluentTheme());
        RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
    }

    public override void OnFrameworkInitializationCompleted()
    {
        var root = BuildRoot();
        switch (ApplicationLifetime)
        {
            case IClassicDesktopStyleApplicationLifetime desktop:
                desktop.MainWindow = new Window
                {
                    Title = "AvaloniaDrmHello",
                    Width = 1480,
                    Height = 320,
                    CanResize = false,
                    Content = root,
                };
                break;
            case ISingleViewApplicationLifetime single:
                single.MainView = root;
                break;
        }
        base.OnFrameworkInitializationCompleted();
    }

    private static Control BuildRoot()
    {
        var surface = new TestSurface();
        var o = Program.Options;
        if (o.Drm && o.Strategy == "root" && o.Rotation != 0)
        {
            return new LayoutTransformControl
            {
                LayoutTransform = new RotateTransform(o.Rotation),
                Child = surface,
            };
        }
        return surface;
    }
}

/// <summary>1480×320 test screen: corner buttons, crosshair, drag trail, info line, quit.</summary>
public sealed class TestSurface : UserControl
{
    private readonly Canvas _canvas = new() { Background = Brushes.Transparent };
    private readonly Line _crossH = new() { Stroke = Brushes.Lime, StrokeThickness = 1 };
    private readonly Line _crossV = new() { Stroke = Brushes.Lime, StrokeThickness = 1 };
    private readonly TextBlock _coords = new() { Foreground = Brushes.Lime, FontSize = 18 };
    private readonly TextBlock _info = new() { Foreground = Brushes.White, FontSize = 18 };
    private readonly Polyline _trail = new() { Stroke = Brushes.Orange, StrokeThickness = 3 };
    private readonly List<Point> _trailPoints = new();
    private long _frames;
    private double? _firstFrameMs;

    public TestSurface()
    {
        Width = 1480;
        Height = 320;
        Background = new SolidColorBrush(Color.Parse("#0A0D12"));

        _canvas.Children.Add(_trail);
        _canvas.Children.Add(_crossH);
        _canvas.Children.Add(_crossV);
        _canvas.Children.Add(_coords);

        var grid = new Grid();
        grid.Children.Add(_canvas);
        grid.Children.Add(Corner("TL", HorizontalAlignment.Left, VerticalAlignment.Top));
        grid.Children.Add(Corner("TR", HorizontalAlignment.Right, VerticalAlignment.Top));
        grid.Children.Add(Corner("BL", HorizontalAlignment.Left, VerticalAlignment.Bottom));
        grid.Children.Add(Corner("BR", HorizontalAlignment.Right, VerticalAlignment.Bottom));

        var quit = BigButton("Quit", 160);
        quit.Click += (_, _) => Quit();
        var clear = BigButton("Clear trail", 200);
        clear.Click += (_, _) =>
        {
            _trailPoints.Clear();
            _trail.Points = new List<Point>();
        };

        grid.Children.Add(new StackPanel
        {
            Orientation = Orientation.Vertical,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Spacing = 16,
            Children =
            {
                _info,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 24,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Children = { clear, ScreenOffButton(), quit },
                },
            },
        });
        Content = grid;

        AddHandler(PointerPressedEvent, OnPointer, handledEventsToo: true);
        AddHandler(PointerMovedEvent, OnPointer, handledEventsToo: true);
        AddHandler(PointerReleasedEvent, OnPointer, handledEventsToo: true);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        var top = TopLevel.GetTopLevel(this);
        top?.RequestAnimationFrame(_ =>
        {
            _firstFrameMs = Program.SinceMain.Elapsed.TotalMilliseconds;
            Console.WriteLine($"first frame after {_firstFrameMs:F0} ms");
            UpdateInfo();
            if (Program.Options.Fps)
                CountFrames(top);
        });
        UpdateInfo();
    }

    private void CountFrames(TopLevel top)
    {
        top.RequestAnimationFrame(_ =>
        {
            _frames++;
            if (_frames % 30 == 0)
                UpdateInfo();
            CountFrames(top);
        });
    }

    private void UpdateInfo()
    {
        var o = Program.Options;
        var client = TopLevel.GetTopLevel(this)?.ClientSize ?? default;
        _info.Text =
            $"surface {Width:F0}×{Height:F0} · toplevel {client.Width:F0}×{client.Height:F0} · " +
            $"{(o.Drm ? "DRM " + o.Card : "desktop")} · rotation {o.Rotation} · strategy {o.Strategy} · " +
            $"first frame {(_firstFrameMs is { } ms ? $"{ms:F0} ms" : "…")}" +
            (o.Fps ? $" · frames {_frames}" : "");
    }

    // Phase 0.6 A: DPMS off from inside the process, back on after 10 s or on the first tap.
    private IDisposable? _darkTimer;
    private readonly Stopwatch _darkSince = new();

    private Button ScreenOffButton()
    {
        var b = BigButton("Screen off 10 s", 240);
        b.Click += (_, _) =>
        {
            if (!Program.Options.Drm) { Console.WriteLine("screen off: desktop mode, no DPMS"); return; }
            if (_darkTimer is not null) return;
            Console.WriteLine(Dpms.Set(Program.Options.Card, Dpms.Off));
            _darkSince.Restart();
            _darkTimer = DispatcherTimer.RunOnce(() => Wake("timer"), TimeSpan.FromSeconds(10));
        };
        return b;
    }

    private void Wake(string why)
    {
        if (_darkTimer is null) return;
        _darkTimer.Dispose();
        _darkTimer = null;
        Console.WriteLine($"wake ({why}) after {_darkSince.Elapsed.TotalSeconds:F1} s: {Dpms.Set(Program.Options.Card, Dpms.On)}");
        InvalidateVisual();
        TopLevel.GetTopLevel(this)?.RequestAnimationFrame(_ =>
            Console.WriteLine($"frame rendered {_darkSince.Elapsed.TotalSeconds:F1} s after screen off"));
    }

    private void OnPointer(object? sender, PointerEventArgs e)
    {
        var p = e.GetPosition(this);
        var kind = e.RoutedEvent == PointerPressedEvent ? "down" : e.RoutedEvent == PointerReleasedEvent ? "up" : "move";
        if (kind == "down" && _darkTimer is not null)
            Wake("tap");
        var pressed = e.GetCurrentPoint(this).Properties.IsLeftButtonPressed;
        if (kind != "move" || pressed)
            Console.WriteLine($"{e.Pointer.Type} {kind} {p.X:F0},{p.Y:F0}");

        _crossH.StartPoint = new Point(0, p.Y);
        _crossH.EndPoint = new Point(Width, p.Y);
        _crossV.StartPoint = new Point(p.X, 0);
        _crossV.EndPoint = new Point(p.X, Height);
        _coords.Text = $"{p.X:F0}, {p.Y:F0}";
        Canvas.SetLeft(_coords, Math.Min(p.X + 8, Width - 120));
        Canvas.SetTop(_coords, Math.Max(p.Y - 28, 0));

        if (kind == "down")
            _trailPoints.Clear();
        if (kind == "down" || (kind == "move" && pressed))
        {
            _trailPoints.Add(p);
            if (_trailPoints.Count > 400)
                _trailPoints.RemoveAt(0);
            _trail.Points = new List<Point>(_trailPoints);
        }
    }

    private static Button BigButton(string text, double width) => new()
    {
        Content = text,
        FontSize = 24,
        Width = width,
        Height = 80,
        HorizontalContentAlignment = HorizontalAlignment.Center,
        VerticalContentAlignment = VerticalAlignment.Center,
    };

    private static Button Corner(string name, HorizontalAlignment h, VerticalAlignment v)
    {
        var normal = new SolidColorBrush(Color.Parse("#1B222C"));
        var flash = new SolidColorBrush(Color.Parse("#4FC3F7"));
        var b = new Button
        {
            Content = name,
            Width = 120,
            Height = 120,
            FontSize = 32,
            HorizontalAlignment = h,
            VerticalAlignment = v,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            Background = normal,
        };
        b.Click += (_, _) =>
        {
            Console.WriteLine($"tapped {name}");
            b.Background = flash;
            DispatcherTimer.RunOnce(() => b.Background = normal, TimeSpan.FromMilliseconds(400));
        };
        return b;
    }

    private static void Quit()
    {
        Console.WriteLine("quit");
        if (Application.Current?.ApplicationLifetime is IControlledApplicationLifetime lifetime)
            lifetime.Shutdown();
        else
            Environment.Exit(0);
    }
}
