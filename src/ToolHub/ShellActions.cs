using System.Windows.Threading;
using ToolHub.Core;
using ToolHub.Features.Converter;
using ToolHub.Features.Optimizer;
using ToolHub.Features.PdfTools;
using ToolHub.Features.Rename;
using ToolHub.Features.Video;

namespace ToolHub;

/// <summary>
/// Exécute les demandes venues du menu clic droit de l'Explorateur.
/// Avec plusieurs fichiers sélectionnés, l'Explorateur lance une commande par fichier : on les regroupe
/// (même action, arrivées à moins d'une seconde d'écart) avant d'agir une seule fois.
/// </summary>
public static class ShellActions
{
    private static readonly Dictionary<string, List<string>> Pending = new();
    private static DispatcherTimer? _timer;

    /// <summary>Arguments d'un lancement : « --action nom fichier… », ou « --show [--page clé] ».</summary>
    public static void Handle(string[] args)
    {
        int i = Array.IndexOf(args, "--action");
        if (i < 0 || i + 1 >= args.Length)
        {
            App.Shell.ShowAndActivate();
            int pg = Array.IndexOf(args, "--page");
            if (pg >= 0 && pg + 1 < args.Length) App.Shell.Navigate(args[pg + 1]);
            return;
        }
        var action = args[i + 1];
        var files = args.Skip(i + 2).Where(a => !a.StartsWith("--")).ToList();
        if (!Pending.TryGetValue(action, out var list)) Pending[action] = list = [];
        foreach (var f in files)
            if (!list.Contains(f, StringComparer.OrdinalIgnoreCase)) list.Add(f);

        _timer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(900) };
        _timer.Tick -= OnTick;
        _timer.Tick += OnTick;
        _timer.Stop();
        _timer.Start();
    }

    private static void OnTick(object? sender, EventArgs e)
    {
        _timer!.Stop();
        var batch = Pending.ToList();
        Pending.Clear();
        foreach (var (action, files) in batch)
        {
            try { Run(action, files); }
            catch (Exception ex)
            {
                Log.Error($"Action « {action} » de l'Explorateur", ex);
                App.Tray.Notify("Action impossible", ex.Message, warning: true);
            }
        }
    }

    private static void Run(string action, List<string> files)
    {
        files = files.Where(f => File.Exists(f) || Directory.Exists(f)).ToList();
        if (files.Count == 0) return;
        Log.Info($"Explorateur : {action} sur {files.Count} élément(s)");
        switch (action)
        {
            case "convert":
                Open<ConverterPage>("converter")?.LoadFromShell(files, null);
                break;
            case "pdfmerge":
                Open<ConverterPage>("converter")?.LoadFromShell(files, TargetFormat.PdfMerge);
                break;
            case "optimize":
                Open<OptimizerPage>("optimizer")?.LoadFromShell(files);
                break;
            case "rename":
                Open<RenamePage>("rename")?.LoadFromShell(files);
                break;
            case "video":
                Open<VideoToolsPage>("video")?.LoadFromShell(files);
                break;
            case "pdfpages":
                Open<PdfToolsPage>("pdftools")?.LoadFromShell(files);
                break;
            case "pdfcompress":
                _ = CompressPdfsAsync(files);
                break;
            case "ocr":
                _ = OcrFilesAsync(files);
                break;
            default:
                Log.Warn("Action inconnue : " + action);
                break;
        }
    }

    private static T? Open<T>(string key) where T : class
    {
        App.Shell.ShowAndActivate();
        App.Shell.Navigate(key);
        return App.Shell.CurrentPage as T;
    }

    /// <summary>Compression directe : « nom_compressé.pdf » à côté de chaque PDF, sans ouvrir de fenêtre.</summary>
    private static async Task CompressPdfsAsync(List<string> files)
    {
        var pdfs = files.Where(ConversionEngine.IsPdf).ToList();
        if (pdfs.Count == 0) return;
        long before = 0, after = 0;
        int done = 0;
        string? last = null;
        var notes = new List<string>();
        foreach (var f in pdfs)
        {
            var output = Format.UniquePath(Path.Combine(Path.GetDirectoryName(f)!, Path.GetFileNameWithoutExtension(f) + "_compressé.pdf"));
            try
            {
                var quality = App.Settings.PdfTools.ImageQuality == PdfImageQuality.Ecran96 ? PdfImageQuality.Ecran96 : PdfImageQuality.Standard150;
                await Task.Run(() => PdfEngine.CompressFile(f, output, quality));
                long a = new FileInfo(f).Length, b = new FileInfo(output).Length;
                if (b >= a * 0.97)
                {
                    File.Delete(output);
                    notes.Add($"{Path.GetFileName(f)} : déjà optimisé.");
                    continue;
                }
                before += a; after += b; done++; last = output;
            }
            catch (Exception ex)
            {
                Log.Error("Compression PDF de " + f, ex);
                notes.Add($"{Path.GetFileName(f)} : {ex.Message}");
            }
        }
        if (done > 0)
        {
            App.Stats.Add(StatKeys.PdfEdits, done);
            var msg = $"{Format.Bytes(before)} → {Format.Bytes(after)} (−{100 - after * 100 / Math.Max(1, before)} %)";
            if (notes.Count > 0) msg += "\n" + string.Join("\n", notes);
            var target = last!;
            App.Tray.Notify(done == 1 ? "PDF compressé" : $"{done} PDF compressés", msg, () => ShellUtil.ShowInFolder(target));
        }
        else App.Tray.Notify("PDF non compressé", string.Join("\n", notes), warning: notes.Any(n => !n.EndsWith("déjà optimisé.")));
    }

    /// <summary>OCR sans ouvrir de fenêtre : le texte de toutes les images est copié, une notification confirme.</summary>
    private static async Task OcrFilesAsync(List<string> files)
    {
        var images = files.Where(ConversionEngine.IsImage).ToList();
        if (images.Count == 0) { App.Tray.Notify("Aucune image", "L'OCR fonctionne sur les images (PNG, JPG…).", warning: true); return; }
        var parts = new List<string>();
        foreach (var f in images)
        {
            try
            {
                var text = await App.Ocr.RecognizeFileAsync(f);
                if (!string.IsNullOrWhiteSpace(text)) parts.Add(text.Trim());
            }
            catch (Exception ex)
            {
                Log.Error("OCR de " + f, ex);
                App.Tray.Notify("OCR impossible", Path.GetFileName(f) + " : " + ex.Message, warning: true);
                return;
            }
        }
        if (parts.Count == 0) { App.Tray.Notify("Aucun texte détecté", images.Count == 1 ? Path.GetFileName(images[0]) : $"{images.Count} images analysées."); return; }
        var all = string.Join(Environment.NewLine + Environment.NewLine, parts);
        ImageUtil.CopyText(all);
        App.Ocr.Add(all);
        App.Tray.Notify("Texte copié", all.Length > 120 ? all[..120] + "…" : all);
    }
}
