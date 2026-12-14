using PdfSharp.Drawing;
using PdfSharp.Pdf.IO;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.Formats.Bmp;
using SixLabors.ImageSharp.Formats.Gif;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.Formats.Tiff;
using SixLabors.ImageSharp.Formats.Webp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using ToolHub.Core;
using Windows.Storage;
using PdfDocument = PdfSharp.Pdf.PdfDocument;
using WinPdf = Windows.Data.Pdf;

namespace ToolHub.Features.Converter;

public enum TargetFormat { Png, Jpg, WebP, Bmp, Gif, Tiff, Ico, PdfSingle, PdfMultiple, PdfMerge }

public static class ConversionEngine
{
    public static readonly string[] ImageExtensions = [".png", ".jpg", ".jpeg", ".jfif", ".webp", ".bmp", ".gif", ".tif", ".tiff", ".tga", ".ico", ".heic", ".heif", ".avif", ".jxr", ".wdp", ".qoi", ".pbm"];

    public static bool IsPdf(string p) => Path.GetExtension(p).Equals(".pdf", StringComparison.OrdinalIgnoreCase);
    public static bool IsImage(string p) => ImageExtensions.Contains(Path.GetExtension(p).ToLowerInvariant());

    public static string Extension(TargetFormat f) => f switch
    {
        TargetFormat.Jpg => ".jpg", TargetFormat.WebP => ".webp", TargetFormat.Bmp => ".bmp", TargetFormat.Gif => ".gif",
        TargetFormat.Tiff => ".tif", TargetFormat.Ico => ".ico", TargetFormat.PdfSingle or TargetFormat.PdfMultiple or TargetFormat.PdfMerge => ".pdf",
        _ => ".png",
    };

    public static IImageEncoder Encoder(TargetFormat f, int quality) => f switch
    {
        TargetFormat.Jpg => new JpegEncoder { Quality = quality },
        TargetFormat.WebP => new WebpEncoder { Quality = quality, FileFormat = quality >= 100 ? WebpFileFormatType.Lossless : WebpFileFormatType.Lossy },
        TargetFormat.Bmp => new BmpEncoder(),
        TargetFormat.Gif => new GifEncoder(),
        TargetFormat.Tiff => new TiffEncoder(),
        _ => new PngEncoder { CompressionLevel = PngCompressionLevel.BestCompression },
    };

    /// <summary>Convertit une image vers un format d'image. Les formats sans transparence reçoivent un fond blanc.</summary>
    public static void ConvertImage(string input, string output, TargetFormat f, int quality)
    {
        using var img = ImageSharpBridge.LoadAny(input);
        if (f is TargetFormat.Jpg or TargetFormat.Bmp) img.Mutate(x => x.BackgroundColor(Color.White));
        if (f == TargetFormat.Ico) { SaveIco(img, output); return; }
        img.Save(output, Encoder(f, quality));
    }

    /// <summary>ICO multi-tailles (16 à 256 px), images PNG embarquées.</summary>
    public static void SaveIco(Image<Bgra32> src, string output)
    {
        int side = Math.Max(src.Width, src.Height);
        using var square = new Image<Bgra32>(side, side, new Bgra32(0, 0, 0, 0));
        square.Mutate(x => x.DrawImage(src, new Point((side - src.Width) / 2, (side - src.Height) / 2), 1f));
        int[] sizes = [16, 24, 32, 48, 64, 128, 256];
        var pngs = sizes.Where(s => s <= Math.Max(16, side)).Select(s =>
        {
            using var r = square.Clone(x => x.Resize(s, s, KnownResamplers.Lanczos3));
            using var ms = new MemoryStream();
            r.SaveAsPng(ms);
            return (s, data: ms.ToArray());
        }).ToList();
        using var fs = File.Create(output);
        using var bw = new BinaryWriter(fs);
        bw.Write((ushort)0); bw.Write((ushort)1); bw.Write((ushort)pngs.Count);
        int offset = 6 + 16 * pngs.Count;
        foreach (var (s, data) in pngs)
        {
            bw.Write((byte)(s >= 256 ? 0 : s)); bw.Write((byte)(s >= 256 ? 0 : s));
            bw.Write((byte)0); bw.Write((byte)0); bw.Write((ushort)1); bw.Write((ushort)32);
            bw.Write(data.Length); bw.Write(offset);
            offset += data.Length;
        }
        foreach (var (_, data) in pngs) bw.Write(data);
    }

    /// <summary>Assemble des images dans un PDF (une page par image).</summary>
    public static void ImagesToPdf(IEnumerable<string> images, string output, bool a4)
    {
        using var doc = new PdfDocument();
        foreach (var path in images)
        {
            using var img = ImageSharpBridge.LoadAny(path);
            img.Mutate(x => x.BackgroundColor(Color.White));
            using var ms = new MemoryStream();
            img.SaveAsJpeg(ms, new JpegEncoder { Quality = 92 });
            ms.Position = 0;
            using var ximg = XImage.FromStream(ms);
            var page = doc.AddPage();
            double wPt = img.Width * 72.0 / 96, hPt = img.Height * 72.0 / 96;
            if (a4)
            {
                page.Width = XUnit.FromMillimeter(210); page.Height = XUnit.FromMillimeter(297);
                if (img.Width > img.Height) { page.Width = XUnit.FromMillimeter(297); page.Height = XUnit.FromMillimeter(210); }
                double margin = 28, pw = page.Width.Point - 2 * margin, ph = page.Height.Point - 2 * margin;
                double s = Math.Min(pw / wPt, ph / hPt);
                if (s > 1) s = Math.Min(s, 1.0); // n'agrandit pas les petites images
                double dw = wPt * s, dh = hPt * s;
                using var gfx = XGraphics.FromPdfPage(page);
                gfx.DrawImage(ximg, (page.Width.Point - dw) / 2, (page.Height.Point - dh) / 2, dw, dh);
            }
            else
            {
                page.Width = XUnit.FromPoint(wPt); page.Height = XUnit.FromPoint(hPt);
                using var gfx = XGraphics.FromPdfPage(page);
                gfx.DrawImage(ximg, 0, 0, wPt, hPt);
            }
        }
        doc.Save(output);
    }

    /// <summary>Fusionne plusieurs PDF dans l'ordre donné.</summary>
    public static void MergePdfs(IEnumerable<string> pdfs, string output)
    {
        using var outDoc = new PdfDocument();
        foreach (var p in pdfs)
        {
            using var input = PdfReader.Open(p, PdfDocumentOpenMode.Import);
            foreach (var page in input.Pages) outDoc.AddPage(page);
        }
        outDoc.Save(output);
    }

    /// <summary>Rend chaque page d'un PDF en image (moteur PDF de Windows). Retourne les fichiers créés.</summary>
    public static async Task<List<string>> PdfToImagesAsync(string pdfPath, string outputDir, TargetFormat f, int quality, int dpi, CancellationToken ct)
    {
        var file = await StorageFile.GetFileFromPathAsync(Path.GetFullPath(pdfPath));
        var pdf = await WinPdf.PdfDocument.LoadFromFileAsync(file);
        var created = new List<string>();
        var baseName = Path.GetFileNameWithoutExtension(pdfPath);
        int digits = pdf.PageCount.ToString().Length;
        for (uint i = 0; i < pdf.PageCount; i++)
        {
            ct.ThrowIfCancellationRequested();
            using var page = pdf.GetPage(i);
            using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
            var opts = new WinPdf.PdfPageRenderOptions
            {
                DestinationWidth = (uint)Math.Max(1, page.Size.Width * dpi / 96.0),
                DestinationHeight = (uint)Math.Max(1, page.Size.Height * dpi / 96.0),
                BackgroundColor = new Windows.UI.Color { A = 255, R = 255, G = 255, B = 255 },
            };
            await page.RenderToStreamAsync(stream, opts);
            using var net = System.IO.WindowsRuntimeStreamExtensions.AsStreamForRead(stream.GetInputStreamAt(0));
            using var img = await Image.LoadAsync<Bgra32>(net, ct);
            var outPath = Format.UniquePath(Path.Combine(outputDir, $"{baseName}_page{(i + 1).ToString().PadLeft(digits, '0')}{Extension(f)}"));
            if (f == TargetFormat.Ico) SaveIco(img, outPath);
            else await img.SaveAsync(outPath, Encoder(f, quality), ct);
            created.Add(outPath);
        }
        return created;
    }
}
