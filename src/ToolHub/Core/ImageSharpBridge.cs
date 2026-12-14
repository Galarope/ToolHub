using System.Windows.Media.Imaging;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace ToolHub.Core;

/// <summary>Conversions entre les images WPF et ImageSharp.</summary>
public static class ImageSharpBridge
{
    public static Image<Bgra32> ToImageSharp(BitmapSource src)
    {
        var px = ImageUtil.GetPixels(src, out _);
        return Image.LoadPixelData<Bgra32>(px, src.PixelWidth, src.PixelHeight);
    }

    public static BitmapSource ToBitmapSource(Image<Bgra32> img)
    {
        var px = new byte[img.Width * img.Height * 4];
        img.CopyPixelDataTo(px);
        return ImageUtil.FromPixels(px, img.Width, img.Height);
    }

    /// <summary>Charge n'importe quelle image : ImageSharp d'abord, puis les codecs Windows (HEIC, AVIF, JXR…).</summary>
    public static Image<Bgra32> LoadAny(string path)
    {
        try { return Image.Load<Bgra32>(path); }
        catch (Exception) when (!Path.GetExtension(path).Equals(".pdf", StringComparison.OrdinalIgnoreCase))
        {
            var bmp = ImageUtil.Load(path);
            return ToImageSharp(bmp);
        }
    }
}
