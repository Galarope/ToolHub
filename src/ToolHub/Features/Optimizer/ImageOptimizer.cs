using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.Formats.Gif;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.Formats.Webp;
using SixLabors.ImageSharp.Processing;
using SixLabors.ImageSharp.Processing.Processors.Quantization;
using ToolHub.Core;

namespace ToolHub.Features.Optimizer;

public sealed record OptimizeResult(string Output, long Before, long After, bool Kept, string Note);

/// <summary>Recompresse des images (JPEG, PNG, WebP, GIF) : qualité réglable, redimensionnement, suppression des métadonnées.</summary>
public static class ImageOptimizer
{
    public static readonly string[] Supported = [".jpg", ".jpeg", ".jfif", ".png", ".webp", ".bmp", ".tif", ".tiff", ".gif"];

    public static OptimizeResult Optimize(string path, OptimizerSettings s)
    {
        long before = new FileInfo(path).Length;
        var ext = Path.GetExtension(path).ToLowerInvariant();
        using var img = Image.Load(path);

        // Les fichiers BMP/TIFF ne sont pas compressés : on les passe en PNG (ou WebP).
        string outExt = s.ConvertToWebp ? ".webp" : ext switch { ".bmp" or ".tif" or ".tiff" => ".png", ".jfif" => ".jpg", _ => ext };

        if (s.MaxDimension > 0 && (img.Width > s.MaxDimension || img.Height > s.MaxDimension))
            img.Mutate(x => x.Resize(new ResizeOptions { Mode = ResizeMode.Max, Size = new Size(s.MaxDimension, s.MaxDimension), Sampler = KnownResamplers.Lanczos3 }));

        if (s.StripMetadata)
        {
            img.Metadata.ExifProfile = null;
            img.Metadata.XmpProfile = null;
            img.Metadata.IptcProfile = null;
            foreach (var f in img.Frames) { f.Metadata.ExifProfile = null; f.Metadata.XmpProfile = null; }
        }
        else img.Mutate(x => x.AutoOrient());

        int jpgQ = s.Preset switch { 0 => 92, 2 => 68, _ => 82 };
        IImageEncoder encoder = outExt switch
        {
            ".jpg" or ".jpeg" => new JpegEncoder { Quality = jpgQ },
            ".webp" => new WebpEncoder
            {
                Quality = s.Preset switch { 0 => 90, 2 => 65, _ => 80 },
                FileFormat = s.Preset == 0 && ext == ".png" ? WebpFileFormatType.Lossless : WebpFileFormatType.Lossy,
                Method = WebpEncodingMethod.BestQuality,
            },
            ".gif" => new GifEncoder(),
            _ => s.Preset == 2
                ? new PngEncoder { CompressionLevel = PngCompressionLevel.BestCompression, ColorType = PngColorType.Palette, Quantizer = new WuQuantizer(new QuantizerOptions { MaxColors = 256, Dither = KnownDitherings.FloydSteinberg }) }
                : new PngEncoder { CompressionLevel = PngCompressionLevel.BestCompression, FilterMethod = PngFilterMethod.Adaptive },
        };

        var dir = Path.GetDirectoryName(path)!;
        var name = Path.GetFileNameWithoutExtension(path);
        var tmp = Path.Combine(AppPaths.TempDir, Guid.NewGuid().ToString("N") + outExt);
        img.Save(tmp, encoder);
        long after = new FileInfo(tmp).Length;

        bool sameFormat = outExt == ext;
        if (after >= before && sameFormat && s.MaxDimension == 0)
        {
            File.Delete(tmp);
            return new OptimizeResult(path, before, before, false, "Déjà optimisée");
        }

        string output = s.Overwrite
            ? Path.Combine(dir, name + outExt)
            : Format.UniquePath(Path.Combine(dir, name + "_opt" + outExt));
        File.Move(tmp, output, true);
        if (s.Overwrite && !sameFormat && !output.Equals(path, StringComparison.OrdinalIgnoreCase))
            Native.SendToRecycleBin([path]);
        return new OptimizeResult(output, before, after, true, "");
    }
}
