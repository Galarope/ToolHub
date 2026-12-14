using System.IO;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Advanced;
using PdfSharp.Pdf.IO;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using ToolHub.Core;

namespace ToolHub.Features.PdfTools;

/// <summary>Une page à écrire : page <see cref="Index"/> (base 0) de <see cref="Source"/>, tournée de <see cref="Rotation"/> degrés en plus.</summary>
public sealed record PageRef(string Source, int Index, int Rotation = 0);

public sealed record ImageCompression(int Images, int Recompressed, long BytesBefore, long BytesAfter);

/// <summary>Opérations sur les pages (PDFsharp) : assembler, découper, recompresser les images.</summary>
public static class PdfEngine
{
    public static int PageCount(string path)
    {
        using var doc = Open(path, PdfDocumentOpenMode.Import);
        return doc.PageCount;
    }

    /// <summary>Ouvre un PDF avec un message clair si c'est impossible (mot de passe, fichier abîmé).</summary>
    public static PdfDocument Open(string path, PdfDocumentOpenMode mode)
    {
        try { return PdfReader.Open(path, mode); }
        catch (Exception ex) when (ex is PdfReaderException or InvalidOperationException or NotImplementedException || ex.GetType().Name.Contains("Pdf"))
        {
            var msg = ex.Message.Contains("password", StringComparison.OrdinalIgnoreCase) || ex.Message.Contains("encrypt", StringComparison.OrdinalIgnoreCase)
                ? "ce PDF est protégé par un mot de passe."
                : "ce PDF n'a pas pu être lu (" + ex.Message + ").";
            throw new InvalidOperationException($"{Path.GetFileName(path)} : {msg}", ex);
        }
    }

    /// <summary>Écrit un nouveau PDF avec les pages données, dans l'ordre. Le fichier de sortie peut être l'un des sources.</summary>
    public static ImageCompression? Build(IReadOnlyList<PageRef> pages, string output, PdfImageQuality quality, CancellationToken ct = default)
    {
        if (pages.Count == 0) throw new InvalidOperationException("Aucune page à enregistrer.");
        var sources = new Dictionary<string, PdfDocument>(StringComparer.OrdinalIgnoreCase);
        string tmp = output + ".toolhub-tmp";
        ImageCompression? result = null;
        try
        {
            using (var outDoc = new PdfDocument())
            {
                foreach (var p in pages)
                {
                    ct.ThrowIfCancellationRequested();
                    if (!sources.TryGetValue(p.Source, out var src)) sources[p.Source] = src = Open(p.Source, PdfDocumentOpenMode.Import);
                    if (p.Index < 0 || p.Index >= src.PageCount) throw new InvalidOperationException($"{Path.GetFileName(p.Source)} : la page {p.Index + 1} n'existe pas.");
                    var added = outDoc.AddPage(src.Pages[p.Index]);
                    int rot = Norm(p.Rotation);
                    if (rot != 0) added.Rotate = Norm(added.Rotate + rot);
                }
                if (pages.Select(p => p.Source).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1)
                {
                    var info = sources[pages[0].Source].Info;
                    if (!string.IsNullOrEmpty(info.Title)) outDoc.Info.Title = info.Title;
                    if (!string.IsNullOrEmpty(info.Author)) outDoc.Info.Author = info.Author;
                }
                outDoc.Options.CompressContentStreams = true;
                if (quality != PdfImageQuality.Inchangees) result = CompressImages(outDoc, quality, ct);
                outDoc.Save(tmp);
            }
            foreach (var d in sources.Values) d.Dispose();
            sources.Clear();
            File.Move(tmp, output, true);
            return result;
        }
        finally
        {
            foreach (var d in sources.Values) d.Dispose();
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
        }
    }

    /// <summary>Recompresse les images d'un PDF existant (pages, signets et formulaires gardés).</summary>
    public static ImageCompression CompressFile(string input, string output, PdfImageQuality quality, CancellationToken ct = default)
    {
        string tmp = output + ".toolhub-tmp";
        try
        {
            ImageCompression r;
            using (var doc = Open(input, PdfDocumentOpenMode.Modify))
            {
                doc.Options.CompressContentStreams = true;
                r = CompressImages(doc, quality == PdfImageQuality.Inchangees ? PdfImageQuality.Standard150 : quality, ct);
                doc.Save(tmp);
            }
            File.Move(tmp, output, true);
            return r;
        }
        finally { try { if (File.Exists(tmp)) File.Delete(tmp); } catch { } }
    }

    private static int Norm(int deg) => ((deg % 360) + 360) % 360;

    // ---------- Découpage ----------
    /// <summary>Groupes de positions (base 0) à écrire, un fichier par groupe.</summary>
    public static List<List<int>> SplitGroups(int count, PdfSplitMode mode, int groupSize, string ranges)
    {
        var result = new List<List<int>>();
        switch (mode)
        {
            case PdfSplitMode.UneParPage:
                for (int i = 0; i < count; i++) result.Add([i]);
                break;
            case PdfSplitMode.ParGroupes:
                int g = Math.Max(1, groupSize);
                for (int i = 0; i < count; i += g) result.Add(Enumerable.Range(i, Math.Min(g, count - i)).ToList());
                break;
            default:
                foreach (var (a, b) in ParseRanges(ranges, count)) result.Add(Enumerable.Range(a - 1, b - a + 1).ToList());
                break;
        }
        return result;
    }

    /// <summary>Lit « 1-3, 4-, 7 » (pages numérotées à partir de 1). « 4- » va jusqu'à la fin.</summary>
    public static List<(int from, int to)> ParseRanges(string text, int count)
    {
        var list = new List<(int, int)>();
        foreach (var raw in text.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var part = raw.Replace(" ", "").Replace('–', '-');
            int a, b;
            int dash = part.IndexOf('-');
            if (dash < 0)
            {
                if (!int.TryParse(part, out a)) throw new FormatException($"« {raw} » n'est pas un numéro de page.");
                b = a;
            }
            else
            {
                var left = part[..dash];
                var right = part[(dash + 1)..];
                a = left.Length == 0 ? 1 : int.TryParse(left, out int l) ? l : throw new FormatException($"« {raw} » : début de plage invalide.");
                b = right.Length == 0 ? count : int.TryParse(right, out int r) ? r : throw new FormatException($"« {raw} » : fin de plage invalide.");
            }
            if (a < 1 || b > count || a > b) throw new FormatException($"« {raw} » : les pages vont de 1 à {count}.");
            list.Add((a, b));
        }
        if (list.Count == 0) throw new FormatException("Indiquez au moins une plage, par exemple « 1-3, 4- ».");
        return list;
    }

    // ---------- Images ----------
    /// <summary>
    /// Recompresse en JPEG les images photo (JPEG ou non compressées, RVB ou gris 8 bits) et les réduit à la résolution choisie.
    /// Les images CMJN, indexées, masques et transparences sont laissées telles quelles. Une image n'est remplacée que si elle maigrit d'au moins 10 %.
    /// </summary>
    public static ImageCompression CompressImages(PdfDocument doc, PdfImageQuality quality, CancellationToken ct = default)
    {
        int dpi = quality == PdfImageQuality.Ecran96 ? 96 : 150;
        int jpegQuality = quality == PdfImageQuality.Ecran96 ? 60 : 70;
        // Une image ne s'affiche jamais plus grande que la plus grande page.
        double maxPageInches = 0;
        foreach (var p in doc.Pages) maxPageInches = Math.Max(maxPageInches, Math.Max(p.Width.Point, p.Height.Point) / 72.0);
        if (maxPageInches <= 0) maxPageInches = 11.7;
        int maxSide = (int)Math.Ceiling(maxPageInches * dpi);

        var all = doc.Internals.GetAllObjects();
        // Les images qui servent de masque à une autre restent intactes.
        var masks = new HashSet<PdfObject>(ReferenceEqualityComparer.Instance);
        foreach (var o in all)
        {
            if (o is not PdfDictionary d || d.Elements.GetName("/Subtype") != "/Image") continue;
            foreach (var key in new[] { "/SMask", "/Mask" })
                if (d.Elements.GetValue(key) is PdfReference r && r.Value is PdfObject m) masks.Add(m);
        }

        int images = 0, recompressed = 0;
        long before = 0, after = 0;
        foreach (var o in all)
        {
            ct.ThrowIfCancellationRequested();
            if (o is not PdfDictionary img || img.Stream is null || img.Elements.GetName("/Subtype") != "/Image") continue;
            images++;
            if (masks.Contains(img)) continue;
            try
            {
                var old = img.Stream.Value;
                var jpeg = TryRecompress(img, maxSide, jpegQuality, out int w, out int h, out bool gray);
                if (jpeg is null || jpeg.Length > old.Length * 0.9) continue;
                img.Stream.Value = jpeg;
                img.Elements.SetInteger("/Length", jpeg.Length);
                img.Elements.SetName("/Filter", "/DCTDecode");
                img.Elements.Remove("/DecodeParms");
                img.Elements.SetInteger("/Width", w);
                img.Elements.SetInteger("/Height", h);
                img.Elements.SetInteger("/BitsPerComponent", 8);
                if (ColorSpaceOf(img) is "/DeviceRGB" or "/DeviceGray") img.Elements.SetName("/ColorSpace", gray ? "/DeviceGray" : "/DeviceRGB");
                before += old.Length; after += jpeg.Length;
                recompressed++;
            }
            catch (Exception ex) { Log.Warn("PDF : image laissée telle quelle : " + ex.Message); }
        }
        return new ImageCompression(images, recompressed, before, after);
    }

    /// <summary>"/DeviceRGB", "/DeviceGray", "/ICCRGB", "/ICCGray" ou autre chose (ignoré).</summary>
    private static string ColorSpaceOf(PdfDictionary img)
    {
        var cs = img.Elements.GetValue("/ColorSpace");
        if (cs is PdfReference r) cs = r.Value;
        if (cs is PdfName n) return n.Value;
        if (cs is PdfArray a && a.Elements.Count == 2 && a.Elements.GetName(0) == "/ICCBased")
        {
            var profile = a.Elements.GetDictionary(1);
            int comps = profile?.Elements.GetInteger("/N") ?? 0;
            return comps == 3 ? "/ICCRGB" : comps == 1 ? "/ICCGray" : "?";
        }
        return "?";
    }

    private static string[] Filters(PdfDictionary img)
    {
        var f = img.Elements.GetValue("/Filter");
        if (f is PdfReference r) f = r.Value;
        if (f is PdfName n) return [n.Value];
        if (f is PdfArray a) return a.Elements.Select(e => (e as PdfName)?.Value ?? "?").ToArray();
        return [];
    }

    private static byte[]? TryRecompress(PdfDictionary img, int maxSide, int quality, out int w, out int h, out bool gray)
    {
        w = img.Elements.GetInteger("/Width");
        h = img.Elements.GetInteger("/Height");
        gray = false;
        if (w < 64 || h < 64) return null; // icônes, puces : rien à gagner
        if (img.Elements.GetBoolean("/ImageMask") || img.Elements.ContainsKey("/Decode") || img.Elements.ContainsKey("/Mask")) return null;
        var cs = ColorSpaceOf(img);
        if (cs is not ("/DeviceRGB" or "/DeviceGray" or "/ICCRGB" or "/ICCGray")) return null;
        gray = cs is "/DeviceGray" or "/ICCGray";
        bool hasSoftMask = img.Elements.ContainsKey("/SMask");
        var filters = Filters(img);

        Image? image = null;
        try
        {
            if (filters is ["/DCTDecode"])
            {
                image = Image.Load(img.Stream!.Value);
            }
            else if (filters.Length == 0 || filters is ["/FlateDecode"])
            {
                if (img.Elements.GetInteger("/BitsPerComponent") != 8) return null;
                var raw = filters.Length == 0 ? img.Stream!.Value : img.Stream!.UnfilteredValue;
                int comps = gray ? 1 : 3;
                if (raw is null || raw.Length < (long)w * h * comps) return null;
                image = gray ? Image.LoadPixelData<L8>(raw.AsSpan(0, w * h), w, h) : Image.LoadPixelData<Rgb24>(raw.AsSpan(0, w * h * 3), w, h);
            }
            else return null;

            if (image.Width != w || image.Height != h) return null;
            // Avec une transparence (SMask), on garde les dimensions pour que le masque corresponde.
            if (!hasSoftMask && Math.Max(w, h) > maxSide)
            {
                double s = (double)maxSide / Math.Max(w, h);
                w = Math.Max(1, (int)Math.Round(w * s));
                h = Math.Max(1, (int)Math.Round(h * s));
                int nw = w, nh = h;
                image.Mutate(x => x.Resize(nw, nh, KnownResamplers.Lanczos3));
            }
            using var ms = new MemoryStream();
            image.SaveAsJpeg(ms, new JpegEncoder
            {
                Quality = quality,
                ColorType = gray ? JpegEncodingColor.Luminance : JpegEncodingColor.YCbCrRatio420,
            });
            return ms.ToArray();
        }
        finally { image?.Dispose(); }
    }
}
