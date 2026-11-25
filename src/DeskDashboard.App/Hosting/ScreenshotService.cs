using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using DeskDashboard.Core.Diagnostics;

namespace DeskDashboard.App.Hosting;

/// <summary>Renders the panel's root view to a PNG on the UI thread (the admin Status page's live screenshot).</summary>
public sealed class ScreenshotService : IScreenshotService
{
    /// <summary>The panel's root view, set once the UI is up.</summary>
    public Control? Target { get; set; }

    public async Task<byte[]?> CaptureAsync(CancellationToken ct = default)
    {
        if (Target is not { } view) return null;
        return await Dispatcher.UIThread.InvokeAsync(() =>
        {
            var size = view.Bounds.Size;
            if (size.Width < 1 || size.Height < 1) return null;
            using var bitmap = new RenderTargetBitmap(new PixelSize((int)size.Width, (int)size.Height), new Vector(96, 96));
            bitmap.Render(view);
            using var stream = new MemoryStream();
            bitmap.Save(stream, PngBitmapEncoderOptions.Default);
            return stream.ToArray();
        }, DispatcherPriority.Background, ct);
    }
}
