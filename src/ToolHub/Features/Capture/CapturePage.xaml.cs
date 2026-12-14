using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Win32;
using ToolHub.Core;

namespace ToolHub.Features.Capture;

public sealed class CaptureThumb
{
    public required string Path { get; init; }
    public required string Label { get; init; }
    public BitmapSource? Thumb { get; set; }
    public bool IsVideo => CaptureService.VideoExtensions.Contains(System.IO.Path.GetExtension(Path), StringComparer.OrdinalIgnoreCase);
    public string Kind => System.IO.Path.GetExtension(Path).TrimStart('.').ToUpperInvariant();
    public string OpenLabel => IsVideo ? "Lire la vidéo" : "Ouvrir l'image";
    /// <summary>Vidéo ouvrable dans les outils vidéo (pas un GIF).</summary>
    public bool IsEditableVideo => IsVideo && Kind != "GIF";
}

public sealed partial class CaptureViewModel : ObservableObject
{
    public CaptureSettings S => App.Settings.Capture;
    public int[] FpsChoices { get; } = [15, 24, 30, 60];
    public ObservableCollection<CaptureThumb> Captures { get; } = [];

    [ObservableProperty] private bool _hasCaptures;
    [ObservableProperty] private string _regionKey = "";
    [ObservableProperty] private string _windowKey = "";
    [ObservableProperty] private string _fullKey = "";
    [ObservableProperty] private string _videoKey = "";
    [ObservableProperty] private string _videoTitle = "Vidéo";
    [ObservableProperty] private string _videoStatus = "";
    [ObservableProperty] private string _ffmpegStatus = "";
    [ObservableProperty] private bool _ffmpegMissing;

    public void RefreshKeys()
    {
        static string K(string id) { var t = App.HotkeyText(id); return t.Length == 0 ? "Pas de raccourci" : t; }
        RegionKey = K("capture.region");
        WindowKey = K("capture.window");
        FullKey = K("capture.full");
        VideoKey = K("capture.video");
        VideoTitle = App.Recorder.IsRecording ? "Arrêter la vidéo" : "Vidéo";
        VideoStatus = App.Recorder.Status;
        var ff = Ffmpeg.Find();
        FfmpegMissing = ff is null && !Ffmpeg.IsDownloading;
        FfmpegStatus = ff is not null ? "Installé : " + ff
            : Ffmpeg.IsDownloading ? "Téléchargement en cours…"
            : "Pas encore installé. Il sera téléchargé automatiquement à la première capture vidéo (environ 100 Mo).";
    }

    public async Task LoadCapturesAsync()
    {
        var files = await Task.Run(() => App.Capture.RecentMedia(40));
        Captures.Clear();
        foreach (var f in files)
            Captures.Add(new CaptureThumb { Path = f.FullName, Label = f.LastWriteTime.ToString("dd/MM/yyyy HH:mm") + " • " + Format.Bytes(f.Length) });
        HasCaptures = Captures.Count > 0;
        // Miniatures chargées en arrière-plan (celles de Windows pour les vidéos).
        foreach (var c in Captures.ToList())
        {
            var thumb = await Task.Run(() =>
            {
                try
                {
                    if (!c.IsVideo || c.Kind == "GIF") return ImageUtil.Load(c.Path, 240);
                    return ShellUtil.Thumbnail(c.Path, 256);
                }
                catch { return null; }
            });
            c.Thumb = thumb;
        }
        var copy = Captures.ToList();
        Captures.Clear();
        foreach (var c in copy) Captures.Add(c);
    }
}

public partial class CapturePage : UserControl, INavigationAware
{
    private readonly CaptureViewModel _vm = new();

    public CapturePage()
    {
        InitializeComponent();
        DataContext = _vm;
        App.Hotkeys.Changed += (_, _) => Dispatcher.BeginInvoke(() => { _vm.RefreshKeys(); CheckPrintScreen(); });
        App.Recorder.StateChanged += (_, _) => Dispatcher.BeginInvoke(_vm.RefreshKeys);
        App.Capture.Captured += (_, _) => Dispatcher.BeginInvoke(async () => await _vm.LoadCapturesAsync());
        App.Recorder.Saved += (_, _) => Dispatcher.BeginInvoke(async () => { _vm.RefreshKeys(); await _vm.LoadCapturesAsync(); });
        Ffmpeg.DownloadProgress += p => Dispatcher.BeginInvoke(() =>
        {
            FfmpegProgress.Visibility = p is > 0 and < 1 ? Visibility.Visible : Visibility.Collapsed;
            FfmpegProgress.Value = p;
            _vm.RefreshKeys();
        });
    }

    public async void OnNavigatedTo()
    {
        _vm.RefreshKeys();
        CheckPrintScreen();
        await _vm.LoadCapturesAsync();
    }

    // Windows 11 réserve Impr. écran pour l'Outil Capture (réglage « Utiliser Impr. écran pour ouvrir la capture d'écran »).
    private void CheckPrintScreen()
    {
        bool uses = App.HotkeyDefs.Any(d => d.Get().Key == System.Windows.Input.Key.Snapshot && App.Hotkeys.IsFailed(d.Id));
        PrintScreenInfo.IsOpen = uses;
        FreePrintScreenBtn.Visibility = uses ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnFreePrintScreen(object sender, RoutedEventArgs e)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(@"Control Panel\Keyboard");
            key.SetValue("PrintScreenKeyForSnippingEnabled", 0, RegistryValueKind.DWord);
            App.RegisterHotkeys();
            CheckPrintScreen();
            if (PrintScreenInfo.IsOpen)
                System.Windows.MessageBox.Show("Le réglage Windows a été modifié. Il faut fermer puis rouvrir votre session Windows (ou redémarrer) pour libérer la touche.",
                    "ToolHub", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex) { Log.Error("Libération de Impr. écran", ex); }
    }

    private void OnRegion(object sender, RoutedEventArgs e) => RunHidden(() => App.Capture.CaptureRegion());
    private void OnWindow(object sender, RoutedEventArgs e) => RunHidden(() => App.Capture.CaptureActiveWindow());
    private void OnFull(object sender, RoutedEventArgs e) => RunHidden(() => App.Capture.CaptureFullscreen());

    private async void OnVideo(object sender, RoutedEventArgs e)
    {
        if (App.Recorder.IsRecording) { await App.Recorder.StopAsync(); return; }
        App.Shell.WindowState = WindowState.Minimized;
        await Task.Delay(350);
        await App.Recorder.StartAsync();
    }

    /// <summary>Réduit ToolHub le temps de la capture pour ne pas le capturer lui-même.</summary>
    private static async void RunHidden(Action action)
    {
        var main = App.Shell;
        main.WindowState = WindowState.Minimized;
        await Task.Delay(350);
        action();
    }

    private static CaptureThumb? ThumbOf(object sender) => (sender as FrameworkElement)?.DataContext as CaptureThumb;

    private void OnThumbClick(object sender, RoutedEventArgs e)
    {
        if (ThumbOf(sender) is not { } t) return;
        if (t.IsVideo) ShellUtil.OpenFile(t.Path);
        else CaptureService.OpenEditor(t.Path);
    }

    private void OnThumbEdit(object sender, RoutedEventArgs e)
    {
        if (ThumbOf(sender) is { } t) CaptureService.OpenEditor(t.Path);
    }

    private void OnThumbVideoTools(object sender, RoutedEventArgs e)
    {
        if (ThumbOf(sender) is not { } t) return;
        App.Shell.Navigate("video");
        (App.Shell.CurrentPage as ToolHub.Features.Video.VideoToolsPage)?.LoadFromShell([t.Path]);
    }

    private void OnThumbPin(object sender, RoutedEventArgs e)
    {
        if (ThumbOf(sender) is { IsVideo: false } t) CaptureService.PinFile(t.Path);
    }

    private void OnThumbShowInFolder(object sender, RoutedEventArgs e)
    {
        if (ThumbOf(sender) is { } t) ShellUtil.ShowInFolder(t.Path);
    }

    private void OnThumbCopy(object sender, RoutedEventArgs e)
    {
        if (ThumbOf(sender) is not { } t) return;
        try
        {
            if (t.IsVideo) Clipboard.SetFileDropList([t.Path]);   // à coller dans Discord, l'Explorateur…
            else ImageUtil.CopyToClipboard(ImageUtil.Load(t.Path));
        }
        catch (Exception ex) { Log.Error("Copie de la capture", ex); }
    }

    private void OnThumbDelete(object sender, RoutedEventArgs e)
    {
        if (ThumbOf(sender) is not { } t) return;
        if (Native.SendToRecycleBin([t.Path]) && !File.Exists(t.Path)) _vm.Captures.Remove(t);
        _vm.HasCaptures = _vm.Captures.Count > 0;
    }

    private void OnOpenFolder(object sender, RoutedEventArgs e) => ShellUtil.OpenFolder(_vm.S.Folder);

    private void OnOpenVideoFolder(object sender, RoutedEventArgs e) => ShellUtil.OpenFolder(_vm.S.VideoFolder);

    private void OnOpenImage(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = "Images|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff;*.webp;*.heic|Tous les fichiers|*.*" };
        if (dlg.ShowDialog() == true) CaptureService.OpenEditor(dlg.FileName);
    }

    private void OnPickFolder(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { InitialDirectory = _vm.S.Folder };
        if (dlg.ShowDialog() == true) _vm.S.Folder = dlg.FolderName;
    }

    private void OnPickVideoFolder(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { InitialDirectory = _vm.S.VideoFolder };
        if (dlg.ShowDialog() == true) _vm.S.VideoFolder = dlg.FolderName;
    }

    private async void OnDownloadFfmpeg(object sender, RoutedEventArgs e)
    {
        var t = Ffmpeg.EnsureAsync();
        _vm.RefreshKeys();
        await t;
        _vm.RefreshKeys();
    }
}
