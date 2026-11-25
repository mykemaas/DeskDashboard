using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using QRCoder;

namespace DeskDashboard.Widgets.Clock;

/// <summary>
/// Draws <see cref="Text"/> as a QR code (QRCoder for the encoding, Avalonia rectangles for the drawing), black on
/// white with the standard quiet zone. Medium error correction is plenty for a short URL on a screen.
/// </summary>
public sealed class QrCode : Control
{
    public static readonly StyledProperty<string?> TextProperty =
        AvaloniaProperty.Register<QrCode, string?>(nameof(Text));

    private bool[,]? _modules;

    static QrCode() => AffectsRender<QrCode>(TextProperty);

    public string? Text
    {
        get => GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TextProperty)
            _modules = Encode(Text);
    }

    /// <summary>The module matrix including the 4-module quiet zone, or null for empty text.</summary>
    internal static bool[,]? Encode(string? text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(text, QRCodeGenerator.ECCLevel.M);
        var rows = data.ModuleMatrix;
        var n = rows.Count;
        var m = new bool[n, n];
        for (var y = 0; y < n; y++)
            for (var x = 0; x < n; x++)
                m[x, y] = rows[y][x];
        return m;
    }

    public override void Render(DrawingContext ctx)
    {
        var size = Math.Min(Bounds.Width, Bounds.Height);
        ctx.DrawRectangle(Brushes.White, null, new Rect(0, 0, Bounds.Width, Bounds.Height), 12, 12);
        if (_modules is null) return;

        var n = _modules.GetLength(0);
        var cell = Math.Floor(size / n); // whole pixels keep the modules crisp
        var offset = new Point((Bounds.Width - cell * n) / 2, (Bounds.Height - cell * n) / 2);
        for (var y = 0; y < n; y++)
            for (var x = 0; x < n; x++)
                if (_modules[x, y])
                    ctx.FillRectangle(Brushes.Black, new Rect(offset.X + x * cell, offset.Y + y * cell, cell, cell));
    }
}
