using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using ToolHub.Core;

namespace ToolHub.Features.Capture;

public sealed class CaptureService(CaptureSettings settings)
{
    private bool _busy;

    /// <summary>Dernières captures enregistrées (chemin), pour la galerie.</summary>
    public event EventHandler<string>? Captured;

    public void CaptureRegion()
    {
        if (_busy || App.Recorder.IsRecording) return;
        _busy = true;
        try
        {
            var r = SelectionOverlay.Pick(PickMode.Region);
            if (r?.Image is { } img) Process(img, r.Area);
        }
        catch (Exception ex) { Fail(ex); }
        finally { _busy = false; }
    }

    /// <summary>Choisit une zone et la garde affichée par-dessus les autres fenêtres, sans l'enregistrer.</summary>
    public void PinRegion()
    {
        if (_busy || App.Recorder.IsRecording) return;
        _busy = true;
        try
        {
            var r = SelectionOverlay.Pick(PickMode.Region, "Choisissez la zone à épingler à l'écran");
            if (r?.Image is { } img) PinWindow.Pin(img, r.Area);
        }
        catch (Exception ex) { Fail(ex); }
        finally { _busy = false; }
    }

    public void CaptureActiveWindow()
    {
        try
        {
            var rect = ScreenCapture.ForegroundWindowBounds();
            if (rect.Width <= 0 || rect.Height <= 0) return;
            Process(ScreenCapture.Capture(rect), rect);
        }
        catch (Exception ex) { Fail(ex); }
    }

    public void CaptureFullscreen()
    {
        try
        {
            var rect = settings.FullscreenTarget == FullscreenTarget.TousLesEcrans ? Native.VirtualScreen : ScreenCapture.ActiveMonitorBounds();
            Process(ScreenCapture.Capture(rect), rect);
        }
        catch (Exception ex) { Fail(ex); }
    }

    /// <summary>Dossier de destination selon le tri par date choisi.</summary>
    public static string TargetFolder(string root, DateSortMode mode, DateTime now) => mode switch
    {
        DateSortMode.ParJour => Path.Combine(root, now.ToString("yyyy"), now.ToString("yyyy-MM-dd")),
        DateSortMode.ParMois => Path.Combine(root, now.ToString("yyyy"), now.ToString("MM") + " - " + now.ToString("MMMM", new System.Globalization.CultureInfo("fr-FR"))),
        DateSortMode.ParAnnee => Path.Combine(root, now.ToString("yyyy")),
        _ => root,
    };

    public string NewFilePath(string extension)
    {
        var now = DateTime.Now;
        var folder = TargetFolder(settings.Folder, settings.SortMode, now);
        var prefix = string.IsNullOrWhiteSpace(settings.FilePrefix) ? "Capture" : settings.FilePrefix.Trim();
        return Format.UniquePath(Path.Combine(folder, $"{prefix}_{now:yyyy-MM-dd_HH-mm-ss}{extension}"));
    }

    private void Process(BitmapSource img, System.Drawing.Rectangle area)
    {
        var path = NewFilePath(settings.ImageFormat == ImageFileFormat.Jpg ? ".jpg" : ".png");
        ImageUtil.Save(img, path, settings.JpgQuality);
        if (settings.CopyToClipboard) ImageUtil.CopyToClipboard(img);
        App.Stats.Add(StatKeys.Screenshots);
        Captured?.Invoke(this, path);

        if (settings.OpenEditorAfter)
        {
            OpenEditor(path);
        }
        else if (settings.ShowNotification)
        {
            var (hint, action) = settings.NotificationClick switch
            {
                NotificationClick.AfficherDansLeDossier => ("Cliquez ici pour l'afficher dans le dossier.", (Action)(() => ShellUtil.ShowInFolder(path))),
                NotificationClick.OuvrirLImage => ("Cliquez ici pour l'ouvrir.", () => ShellUtil.OpenFile(path)),
                // Écran entier : l'épingle à sa place recouvrirait tout l'écran, elle apparaît donc réduite au centre.
                NotificationClick.Epingler => ("Cliquez ici pour l'épingler à l'écran.", () => PinWindow.Pin(img, IsWholeMonitor(area) ? null : area, path)),
                _ => ("Cliquez ici pour l'annoter.", () => OpenEditor(path)),
            };
            var msg = (settings.CopyToClipboard ? "Copiée dans le presse-papiers. " : "") + hint;
            App.Tray.Notify($"Capture enregistrée ({img.PixelWidth} × {img.PixelHeight})", msg, action);
        }
    }

    private static bool IsWholeMonitor(System.Drawing.Rectangle area)
    {
        var mon = Native.MonitorBoundsAt(area.Left + area.Width / 2, area.Top + area.Height / 2);
        return area.Width >= mon.Width * 0.9 && area.Height >= mon.Height * 0.9;
    }

    /// <summary>Épingle une image enregistrée (galerie, éditeur…) au centre de l'écran.</summary>
    public static void PinFile(string path)
    {
        try { PinWindow.Pin(ImageUtil.Load(path), null, path); }
        catch (Exception ex) { Fail(ex); }
    }

    public static readonly string[] ImageExtensions = [".png", ".jpg", ".jpeg"];
    public static readonly string[] VideoExtensions = [".mp4", ".gif", ".webm", ".mkv"];

    /// <summary>Images et vidéos récentes (dossiers des captures et des vidéos), les plus récentes d'abord.</summary>
    public List<FileInfo> RecentMedia(int max = 60)
    {
        IEnumerable<FileInfo> Scan(string folder, string[] exts)
        {
            try
            {
                var dir = new DirectoryInfo(folder);
                if (!dir.Exists) return [];
                return dir.EnumerateFiles("*.*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true })
                    .Where(f => exts.Contains(f.Extension, StringComparer.OrdinalIgnoreCase))
                    .OrderByDescending(f => f.LastWriteTime).Take(max).ToList();
            }
            catch { return []; }
        }
        return Scan(settings.Folder, ImageExtensions)
            .Concat(Scan(settings.VideoFolder, VideoExtensions))
            .GroupBy(f => f.FullName, StringComparer.OrdinalIgnoreCase).Select(g => g.First())
            .OrderByDescending(f => f.LastWriteTime).Take(max).ToList();
    }

    public static void OpenEditor(string path)
    {
        var w = new ImageEditorWindow(path);
        w.Show();
        w.Activate();
    }

    private static void Fail(Exception ex)
    {
        Log.Error("Capture d'écran", ex);
        App.Tray.Notify("Capture impossible", ex.Message, warning: true);
    }

    /// <summary>Captures présentes dans le dossier, les plus récentes d'abord.</summary>
    public List<FileInfo> RecentCaptures(int max = 60)
    {
        try
        {
            var dir = new DirectoryInfo(settings.Folder);
            if (!dir.Exists) return [];
            return dir.EnumerateFiles("*.*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true })
                .Where(f => f.Extension.Equals(".png", StringComparison.OrdinalIgnoreCase) || f.Extension.Equals(".jpg", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(f => f.LastWriteTime)
                .Take(max)
                .ToList();
        }
        catch { return []; }
    }
}
