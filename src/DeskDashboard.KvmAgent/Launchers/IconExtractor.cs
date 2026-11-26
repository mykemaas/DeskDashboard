using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace DeskDashboard.KvmAgent.Launchers;

/// <summary>
/// A launcher's icon as a PNG for the panel's tiles: the shell's own image for the target
/// (<c>IShellItemImageFactory</c>: exe, .lnk, Store app, folder, a URL scheme's handler) or the launcher's
/// <c>Icon</c> override, at most <see cref="Size"/> px. Call on an STA thread (<see cref="Sta"/>).
/// </summary>
public static class IconExtractor
{
    public const int Size = 96;
    private static readonly Guid IID_IShellItemImageFactory = new("bcc18b79-ba16-442f-80c4-8a59c30c463b");
    private const int SIIGBF_BIGGERSIZEOK = 0x1, SIIGBF_ICONONLY = 0x4;

    /// <summary>PNG bytes, or null when there's no icon to be had (a bare URL, a missing file).</summary>
    public static byte[]? Extract(Launcher launcher)
    {
        try
        {
            if (launcher.Icon is { } custom)
            {
                var path = Environment.ExpandEnvironmentVariables(custom);
                if (File.Exists(path))
                {
                    using var source = Image.FromFile(path);
                    return ToPng(source);
                }
            }
            var target = Environment.ExpandEnvironmentVariables(launcher.Target.Trim());
            using var bitmap = ShellImage(target);
            return bitmap is null ? null : ToPng(bitmap);
        }
        catch (Exception ex) when (ex is COMException or ArgumentException or OutOfMemoryException or ExternalException or IOException)
        {
            return null;
        }
    }

    /// <summary>First 8 bytes of the PNG's SHA-256 as 16 lowercase hex characters (matches <c>IconDto.IsHash</c>).</summary>
    public static string Hash(byte[] png) => Convert.ToHexStringLower(SHA256.HashData(png)[..8]);

    /// <summary>
    /// A stable id for a launcher's icon: its target and icon override, plus the files' size and date. The shell's
    /// rendering isn't byte-for-byte repeatable, so hashing the PNG would give the Pi a new file after every agent
    /// restart; this changes only when the launcher or the app itself changes.
    /// </summary>
    public static string Key(Launcher launcher)
    {
        static string Stamp(string? path)
        {
            if (path is null) return "";
            var p = Environment.ExpandEnvironmentVariables(path.Trim());
            return File.Exists(p) ? $"{p}|{new FileInfo(p).Length}|{File.GetLastWriteTimeUtc(p).Ticks}" : p;
        }
        var key = $"{Stamp(launcher.Target)}#{Stamp(launcher.Icon)}#{Size}";
        return Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(key))[..8]);
    }

    private static Bitmap? ShellImage(string parsingName)
    {
        var iid = IID_IShellItemImageFactory;
        if (SHCreateItemFromParsingName(parsingName, 0, ref iid, out var factory) != 0 || factory is null) return null;
        try
        {
            if (factory.GetImage(new SIZE(Size, Size), SIIGBF_BIGGERSIZEOK | SIIGBF_ICONONLY, out var hbitmap) != 0) return null;
            try { return FromDibSection(hbitmap); }
            finally { DeleteObject(hbitmap); }
        }
        finally
        {
            Marshal.ReleaseComObject(factory);
        }
    }

    /// <summary>Copies a 32 bpp DIB section with its alpha (Image.FromHbitmap drops it), flipping bottom-up DIBs.</summary>
    private static Bitmap? FromDibSection(nint hbitmap)
    {
        var ds = new DIBSECTION();
        if (GetObject(hbitmap, Marshal.SizeOf<DIBSECTION>(), ref ds) == 0 || ds.dsBm.bmBitsPixel != 32 || ds.dsBm.bmBits == 0)
            return Image.FromHbitmap(hbitmap);
        var w = ds.dsBm.bmWidth;
        var h = ds.dsBm.bmHeight;
        using var view = new Bitmap(w, h, ds.dsBm.bmWidthBytes, PixelFormat.Format32bppPArgb, ds.dsBm.bmBits);
        var copy = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(copy)) g.DrawImage(view, 0, 0, w, h);
        if (ds.dsBmih.biHeight > 0) copy.RotateFlip(RotateFlipType.RotateNoneFlipY);
        return copy;
    }

    private static byte[] ToPng(Image source)
    {
        var scale = Math.Min(1.0, (double)Size / Math.Max(source.Width, source.Height));
        var w = Math.Max(1, (int)Math.Round(source.Width * scale));
        var h = Math.Max(1, (int)Math.Round(source.Height * scale));
        using var resized = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(resized))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.DrawImage(source, 0, 0, w, h);
        }
        using var ms = new MemoryStream();
        resized.Save(ms, ImageFormat.Png);
        return ms.ToArray();
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct SIZE(int cx, int cy)
    {
        public readonly int cx = cx, cy = cy;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAP
    {
        public int bmType, bmWidth, bmHeight, bmWidthBytes;
        public ushort bmPlanes, bmBitsPixel;
        public nint bmBits;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth, biHeight;
        public ushort biPlanes, biBitCount;
        public uint biCompression, biSizeImage;
        public int biXPelsPerMeter, biYPelsPerMeter;
        public uint biClrUsed, biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DIBSECTION
    {
        public BITMAP dsBm;
        public BITMAPINFOHEADER dsBmih;
        public uint dsBitfields0, dsBitfields1, dsBitfields2;
        public nint dshSection;
        public uint dsOffset;
    }

    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig] int GetImage(SIZE size, int flags, out nint phbm);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    private static extern int SHCreateItemFromParsingName(string path, nint bindCtx, ref Guid riid, out IShellItemImageFactory? item);

    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint obj);
    [DllImport("gdi32.dll")] private static extern int GetObject(nint obj, int size, ref DIBSECTION ds);
}
