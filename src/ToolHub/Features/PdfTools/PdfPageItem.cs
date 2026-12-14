using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using Windows.Storage;
using WinPdf = Windows.Data.Pdf;

namespace ToolHub.Features.PdfTools;

/// <summary>Une page affichée dans l'éditeur.</summary>
public sealed partial class PdfPageItem : ObservableObject
{
    public required string Source { get; init; }
    public required int Index { get; init; }
    public required int SourceNumber { get; init; }
    public required Brush SourceBrush { get; init; }

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Transform))] private int _rotation;
    [ObservableProperty] private ImageSource? _thumbnail;
    [ObservableProperty] private int _position;

    public string SourceName => Path.GetFileNameWithoutExtension(Source);
    public string Label => $"p. {Index + 1}";
    public string Tip => $"{Path.GetFileName(Source)}, page {Index + 1}";

    /// <summary>Rotation affichée sur la miniature.</summary>
    public Transform Transform => Rotation == 0 ? System.Windows.Media.Transform.Identity : new RotateTransform(Rotation);

    public PageRef ToRef() => new(Source, Index, Rotation);
}

/// <summary>Miniatures rendues par le moteur PDF de Windows.</summary>
public static class PdfThumbnails
{
    public static async Task<WinPdf.PdfDocument> LoadAsync(string path)
    {
        var file = await StorageFile.GetFileFromPathAsync(Path.GetFullPath(path));
        return await WinPdf.PdfDocument.LoadFromFileAsync(file);
    }

    public static async Task<BitmapSource?> RenderAsync(WinPdf.PdfDocument doc, int index, int width)
    {
        using var page = doc.GetPage((uint)index);
        using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
        double ratio = page.Size.Height / Math.Max(1, page.Size.Width);
        var opts = new WinPdf.PdfPageRenderOptions
        {
            DestinationWidth = (uint)width,
            DestinationHeight = (uint)Math.Max(1, width * ratio),
            BackgroundColor = new Windows.UI.Color { A = 255, R = 255, G = 255, B = 255 },
        };
        await page.RenderToStreamAsync(stream, opts);
        using var net = System.IO.WindowsRuntimeStreamExtensions.AsStreamForRead(stream.GetInputStreamAt(0));
        var ms = new MemoryStream();
        await net.CopyToAsync(ms);
        ms.Position = 0;
        var bi = new BitmapImage();
        bi.BeginInit();
        bi.CacheOption = BitmapCacheOption.OnLoad;
        bi.StreamSource = ms;
        bi.EndInit();
        bi.Freeze();
        return bi;
    }
}
