using System.Drawing;
using System.Drawing.Imaging;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ToolHub.Core;

/// <summary>Fenêtre visible à l'écran (pour la sélection d'une fenêtre au survol).</summary>
public sealed record WindowInfo(IntPtr Handle, Rectangle Bounds, string Title);

public static class ScreenCapture
{
    /// <summary>Capture une zone de l'écran (pixels physiques, coordonnées du bureau virtuel).</summary>
    public static BitmapSource Capture(Rectangle area)
    {
        if (area.Width <= 0 || area.Height <= 0) throw new ArgumentException("Zone de capture vide.", nameof(area));
        using var bmp = new Bitmap(area.Width, area.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            // BitBlt direct : Graphics.CopyFromScreen refuse la combinaison SRCCOPY | CAPTUREBLT
            // (InvalidEnumArgumentException sous .NET récent). CAPTUREBLT inclut les fenêtres superposées.
            IntPtr dst = g.GetHdc();
            IntPtr src = GetDC(IntPtr.Zero);
            try
            {
                if (!BitBlt(dst, 0, 0, area.Width, area.Height, src, area.Left, area.Top, SRCCOPY | CAPTUREBLT))
                    throw new System.ComponentModel.Win32Exception(System.Runtime.InteropServices.Marshal.GetLastWin32Error(), "Capture de l'écran impossible");
            }
            finally
            {
                ReleaseDC(IntPtr.Zero, src);
                g.ReleaseHdc(dst);
            }
        }
        return ToBitmapSource(bmp);
    }

    private const int SRCCOPY = 0x00CC0020, CAPTUREBLT = 0x40000000;

    [System.Runtime.InteropServices.DllImport("gdi32.dll", SetLastError = true)]
    private static extern bool BitBlt(IntPtr hdcDest, int x, int y, int cx, int cy, IntPtr hdcSrc, int x1, int y1, int rop);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hWnd);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    public static BitmapSource CaptureVirtualScreen() => Capture(Native.VirtualScreen);

    public static BitmapSource ToBitmapSource(Bitmap bmp)
    {
        var rect = new Rectangle(0, 0, bmp.Width, bmp.Height);
        var data = bmp.LockBits(rect, ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        try
        {
            var src = BitmapSource.Create(bmp.Width, bmp.Height, 96, 96, PixelFormats.Bgra32, null,
                data.Scan0, data.Stride * bmp.Height, data.Stride);
            // Les captures d'écran sont opaques : on force l'alpha pour éviter des surprises au collage.
            var opaque = new FormatConvertedBitmap(src, PixelFormats.Bgr32, null, 0);
            var result = new FormatConvertedBitmap(opaque, PixelFormats.Bgra32, null, 0);
            var wb = new WriteableBitmap(result);
            wb.Freeze();
            return wb;
        }
        finally { bmp.UnlockBits(data); }
    }

    /// <summary>Liste des fenêtres visibles, de la plus haute à la plus basse dans l'ordre Z.</summary>
    public static List<WindowInfo> VisibleWindows(IntPtr exclude = default)
    {
        var list = new List<WindowInfo>();
        var shell = Native.GetShellWindow();
        Native.EnumWindows((h, _) =>
        {
            if (h == exclude || h == shell || !Native.IsWindowVisible(h) || Native.IsIconic(h) || Native.IsCloaked(h)) return true;
            var r = Native.GetWindowBounds(h);
            if (r.Width < 20 || r.Height < 20) return true;
            var cls = Native.GetClass(h);
            if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return true;
            list.Add(new WindowInfo(h, new Rectangle(r.Left, r.Top, r.Width, r.Height), Native.GetWindowTitle(h)));
            return true;
        }, IntPtr.Zero);
        return list;
    }

    public static Rectangle ForegroundWindowBounds()
    {
        var h = Native.GetForegroundWindow();
        var r = Native.GetWindowBounds(h);
        var rect = new Rectangle(r.Left, r.Top, r.Width, r.Height);
        rect.Intersect(Native.VirtualScreen);
        return rect;
    }

    public static Rectangle ActiveMonitorBounds()
    {
        Native.GetCursorPos(out var p);
        return Native.MonitorBoundsAt(p.X, p.Y);
    }
}

public static class ImageUtil
{
    public static BitmapSource Crop(BitmapSource src, Int32Rect r)
    {
        var c = new CroppedBitmap(src, r);
        var wb = new WriteableBitmap(c);
        wb.Freeze();
        return wb;
    }

    public static BitmapSource ToBgra(BitmapSource src)
    {
        if (src.Format == PixelFormats.Bgra32) return src;
        var c = new FormatConvertedBitmap(src, PixelFormats.Bgra32, null, 0);
        c.Freeze();
        return c;
    }

    public static byte[] GetPixels(BitmapSource src, out int stride)
    {
        src = ToBgra(src);
        stride = src.PixelWidth * 4;
        var buf = new byte[stride * src.PixelHeight];
        src.CopyPixels(buf, stride, 0);
        return buf;
    }

    public static BitmapSource FromPixels(byte[] pixels, int width, int height)
    {
        var b = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
        b.Freeze();
        return b;
    }

    public static BitmapEncoder EncoderFor(string path, int jpgQuality = 92)
    {
        return Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".jpg" or ".jpeg" => new JpegBitmapEncoder { QualityLevel = jpgQuality },
            ".bmp" => new BmpBitmapEncoder(),
            ".gif" => new GifBitmapEncoder(),
            ".tif" or ".tiff" => new TiffBitmapEncoder(),
            _ => new PngBitmapEncoder(),
        };
    }

    public static void Save(BitmapSource img, string path, int jpgQuality = 92)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var enc = EncoderFor(path, jpgQuality);
        BitmapSource frame = img;
        if (enc is JpegBitmapEncoder or BmpBitmapEncoder) frame = new FormatConvertedBitmap(img, PixelFormats.Bgr24, null, 0);
        enc.Frames.Add(BitmapFrame.Create(frame));
        var tmp = path + ".tmp";
        using (var fs = File.Create(tmp)) enc.Save(fs);
        File.Move(tmp, path, true);
    }

    /// <summary>Charge une image sans verrouiller le fichier.</summary>
    public static BitmapSource Load(string path, int decodeWidth = 0)
    {
        var bi = new BitmapImage();
        bi.BeginInit();
        bi.CacheOption = BitmapCacheOption.OnLoad;
        bi.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
        if (decodeWidth > 0) bi.DecodePixelWidth = decodeWidth;
        bi.UriSource = new Uri(path);
        bi.EndInit();
        bi.Freeze();
        return bi;
    }

    public static void CopyToClipboard(BitmapSource img)
    {
        for (int i = 0; i < 5; i++)
        {
            try { Clipboard.SetImage(img); return; }
            catch (System.Runtime.InteropServices.COMException) { Thread.Sleep(50); }
        }
    }

    public static void CopyText(string text)
    {
        for (int i = 0; i < 5; i++)
        {
            try { Clipboard.SetDataObject(text, true); return; }
            catch (System.Runtime.InteropServices.COMException) { Thread.Sleep(50); }
        }
    }

    /// <summary>Redimensionne avec un filtrage de bonne qualité (WPF).</summary>
    public static BitmapSource Scale(BitmapSource src, double factor)
    {
        var t = new TransformedBitmap(src, new ScaleTransform(factor, factor));
        var wb = new WriteableBitmap(t);
        wb.Freeze();
        return wb;
    }
}
