using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;
using ToolHub.Core;
using ToolHub.Features.Capture;
using Wpf.Ui.Controls;

namespace ToolHub.Features.Video;

public partial class VideoToolsPage : UserControl, IFileDropTarget, INavigationAware
{
    public VideoToolsSettings S => App.Settings.VideoTools;
    public int[] GifFpsChoices { get; } = [10, 12, 15, 20, 25, 30];
    public int[] GifWidthChoices { get; } = [320, 480, 640, 800, 960, 1280];

    private string? _path;
    private MediaInfo? _info;
    private TimeSpan _start, _end;
    private bool _playing, _syncing, _running;
    private CancellationTokenSource? _cts;
    private string? _lastOutput;
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromMilliseconds(80) };

    public VideoToolsPage()
    {
        InitializeComponent();
        DataContext = this;
        _clock.Tick += OnClock;
        SyncActionButtons();
        PropertyChangedEventHandler h = (_, e) =>
        {
            if (e.PropertyName is nameof(VideoToolsSettings.Action) or nameof(VideoToolsSettings.TargetMb) or nameof(VideoToolsSettings.Mute))
                Dispatcher.BeginInvoke(() => { SyncActionButtons(); UpdateOptions(); });
        };
        S.PropertyChanged += h;
        Unloaded += (_, _) => Pause();
        UpdateOptions();
    }

    public void OnNavigatedTo() { }

    // ---------- Ouverture ----------
    public void OnFilesDropped(string[] paths) => LoadFromShell(paths);

    /// <summary>Depuis le menu clic droit, le glisser-déposer ou la page Captures.</summary>
    public void LoadFromShell(IEnumerable<string> paths)
    {
        var video = paths.FirstOrDefault(VideoTools.IsVideo);
        if (video is null) { StatusText.Text = "Aucune vidéo dans la sélection (MP4, MKV, WebM, MOV…)."; return; }
        _ = OpenAsync(video);
    }

    private void OnOpen(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Filter = "Vidéos|" + string.Join(';', VideoTools.Extensions.Select(x => "*" + x)) + "|Tous les fichiers|*.*",
            InitialDirectory = Directory.Exists(App.Settings.Capture.VideoFolder) ? App.Settings.Capture.VideoFolder : "",
        };
        if (dlg.ShowDialog() == true) _ = OpenAsync(dlg.FileName);
    }

    public async Task OpenAsync(string path)
    {
        if (_running) { StatusText.Text = "Attendez la fin de l'opération en cours (ou annulez-la)."; return; }
        Pause();
        ResultPanel.Visibility = Visibility.Collapsed;
        StatusText.Text = Ffmpeg.Find() is null ? "Téléchargement de FFmpeg (une seule fois, environ 100 Mo)…" : "Analyse de la vidéo…";
        MediaInfo info;
        try
        {
            if (await Ffmpeg.EnsureAsync() is null) { StatusText.Text = "FFmpeg est nécessaire pour les outils vidéo, et son téléchargement a échoué."; return; }
            info = await VideoTools.ProbeAsync(path);
        }
        catch (Exception ex)
        {
            Log.Error("Analyse de " + path, ex);
            StatusText.Text = "Impossible de lire cette vidéo : " + ex.Message;
            return;
        }

        _path = path;
        _info = info;
        _start = TimeSpan.Zero;
        _end = info.Duration;
        _syncing = true;
        Timeline.Maximum = Math.Max(0.1, info.Duration.TotalSeconds);
        Timeline.Value = 0;
        _syncing = false;

        DropHint.Visibility = Visibility.Collapsed;
        PlayerHost.Visibility = Visibility.Visible;
        PreviewError.Visibility = Visibility.Collapsed;
        TimelinePanel.IsEnabled = OptionsPanel.IsEnabled = RunBtn.IsEnabled = true;
        Player.Source = new Uri(path);
        // Lecture puis pause immédiate : affiche la première image.
        Player.Play();
        Player.Pause();

        var parts = new List<string> { Path.GetFileName(path) };
        if (info.HasVideo) parts.Add($"{info.Width}×{info.Height}" + (info.Fps > 0 ? $" à {info.Fps:0.##} i/s" : ""));
        parts.Add(info.Duration > TimeSpan.Zero ? VideoTools.FormatTime(info.Duration) : "durée inconnue");
        try { parts.Add(Format.Bytes(new FileInfo(path).Length)); } catch { }
        parts.Add(info.HasAudio ? "son : " + info.AudioCodec : "sans son");
        InfoText.Text = string.Join("  •  ", parts);
        InfoText.ToolTip = path;
        StatusText.Text = "";
        UpdateRange();
        UpdateTime();
    }

    private void OnMediaOpened(object sender, RoutedEventArgs e)
    {
        // Durée absente de l'analyse FFmpeg : celle du lecteur.
        if (_info is { Duration.Ticks: 0 } && Player.NaturalDuration.HasTimeSpan)
        {
            _info = _info with { Duration = Player.NaturalDuration.TimeSpan };
            _end = _info.Duration;
            Timeline.Maximum = Math.Max(0.1, _info.Duration.TotalSeconds);
            UpdateRange();
        }
    }

    private void OnMediaFailed(object? sender, ExceptionRoutedEventArgs e)
    {
        Log.Warn("Aperçu vidéo impossible : " + e.ErrorException?.Message);
        PreviewError.Visibility = Visibility.Visible;
    }

    private void OnMediaEnded(object sender, RoutedEventArgs e) => Pause();

    // ---------- Lecture ----------
    private TimeSpan Position => TimeSpan.FromSeconds(Timeline.Value);

    private void OnPlayPause(object sender, RoutedEventArgs e)
    {
        if (_path is null) return;
        if (_playing) { Pause(); return; }
        // Lecture de l'extrait : depuis son début si on est en dehors.
        if (Position < _start || Position >= _end - TimeSpan.FromMilliseconds(100)) Seek(_start);
        Player.Play();
        _playing = true;
        _clock.Start();
        PlayBtn.Icon = new SymbolIcon(SymbolRegular.Pause24);
    }

    private void Pause()
    {
        if (!_playing) return;
        Player.Pause();
        _playing = false;
        _clock.Stop();
        PlayBtn.Icon = new SymbolIcon(SymbolRegular.Play24);
    }

    private void Seek(TimeSpan t)
    {
        _syncing = true;
        Timeline.Value = t.TotalSeconds;
        _syncing = false;
        Player.Position = t;
        UpdateTime();
    }

    private void OnClock(object? sender, EventArgs e)
    {
        var pos = Player.Position;
        if (_end > _start && pos >= _end) { Pause(); pos = _end; Player.Position = _end; }
        _syncing = true;
        Timeline.Value = pos.TotalSeconds;
        _syncing = false;
        UpdateTime();
    }

    private void OnTimelineChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncing || _path is null) return;
        Player.Position = Position;
        UpdateTime();
    }

    private void UpdateTime() =>
        TimeText.Text = $"{VideoTools.FormatTime(Position)} / {VideoTools.FormatTime(_info?.Duration ?? TimeSpan.Zero)}";

    // ---------- Plage ----------
    private void OnSetStart(object sender, RoutedEventArgs e)
    {
        _start = Position;
        if (_end <= _start) _end = _info?.Duration ?? _start;
        UpdateRange();
    }

    private void OnSetEnd(object sender, RoutedEventArgs e)
    {
        _end = Position;
        if (_end <= _start) _start = TimeSpan.Zero;
        UpdateRange();
    }

    private void OnResetRange(object sender, RoutedEventArgs e)
    {
        _start = TimeSpan.Zero;
        _end = _info?.Duration ?? TimeSpan.Zero;
        UpdateRange();
    }

    private void OnRangeKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) OnRangeTextCommitted(sender, e);
    }

    private void OnRangeTextCommitted(object sender, RoutedEventArgs e)
    {
        if (_info is null) return;
        var box = (System.Windows.Controls.TextBox)sender;
        if (VideoTools.TryParseTime(box.Text, out var t))
        {
            var dur = _info.Duration > TimeSpan.Zero ? _info.Duration : TimeSpan.MaxValue;
            if (t > dur) t = dur;
            if (box == StartBox) { _start = t; if (_end <= _start) _end = _info.Duration; }
            else { _end = t; if (_end <= _start) _start = TimeSpan.Zero; }
        }
        UpdateRange(); // remet le texte au propre (ou l'ancienne valeur si la saisie est invalide)
    }

    private void UpdateRange()
    {
        double dur = _info?.Duration.TotalSeconds ?? 0;
        if (dur > 0)
        {
            RangeBefore.Width = new GridLength(_start.TotalSeconds, GridUnitType.Star);
            RangeSel.Width = new GridLength(Math.Max(0.0001, (_end - _start).TotalSeconds), GridUnitType.Star);
            RangeAfter.Width = new GridLength(Math.Max(0, dur - _end.TotalSeconds), GridUnitType.Star);
        }
        StartBox.Text = VideoTools.FormatTime(_start);
        EndBox.Text = VideoTools.FormatTime(_end);
        bool whole = _start == TimeSpan.Zero && (dur == 0 || _end >= _info!.Duration);
        SelectionText.Text = _info is null || whole ? "" : "Extrait de " + VideoTools.FormatTime(_end - _start);
        UpdateOptions();
    }

    // ---------- Options ----------
    private void SyncActionButtons()
    {
        foreach (var rb in new[] { ActCut, ActCompress, ActAudio, ActGif })
            if ((VideoAction)rb.Tag == S.Action && rb.IsChecked != true) rb.IsChecked = true;
    }

    private void OnActionChecked(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton { Tag: VideoAction a }) S.Action = a;
    }

    private void OnPresetSize(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string t } && int.TryParse(t, out var mb)) S.TargetMb = mb;
    }

    private VideoJob? BuildJob() => _path is null || _info is null ? null : new VideoJob
    {
        Input = _path, Info = _info, Start = _start, End = _end, Mute = S.Mute, FastCut = S.FastCut,
        TargetMb = Math.Max(1, S.TargetMb), AudioFormat = S.AudioFormat, GifFps = S.GifFps, GifWidth = S.GifWidth,
    };

    private void UpdateOptions()
    {
        RunBtn.Content = S.Action switch
        {
            VideoAction.Compresser => $"Compresser ({S.TargetMb} Mo)",
            VideoAction.ExtraireLeSon => "Extraire le son",
            VideoAction.Gif => "Créer le GIF",
            _ => "Couper",
        };
        PlanText.Foreground = (System.Windows.Media.Brush)FindResource("TextFillColorSecondaryBrush");
        if (S.Action != VideoAction.Compresser || BuildJob() is not { } job) { PlanText.Text = ""; return; }
        if (job.Info.Duration <= TimeSpan.Zero) { PlanText.Text = "Durée inconnue : impossible de viser une taille."; return; }
        try
        {
            long size = new FileInfo(job.Input).Length;
            bool whole = job.Start == TimeSpan.Zero && job.RangeEnd >= job.Info.Duration;
            PlanText.Text = whole && size <= VideoTools.TargetBytes(job.TargetMb)
                ? $"La vidéo fait déjà {Format.Bytes(size)}, sous la taille visée : rien à compresser. Coupez un extrait ou choisissez une taille plus petite."
                : VideoTools.PlanCompression(job.Info, job.Length, job.TargetMb, job.Mute, VideoTools.SourceKbps(job.Input, job.Info)).Describe(job.Info)
                  + ". Deux passes : compter environ le double de la durée d'un simple réencodage.";
        }
        catch (Exception ex)
        {
            PlanText.Text = ex.Message;
            PlanText.Foreground = (System.Windows.Media.Brush)FindResource("SystemFillColorCautionBrush");
        }
    }

    // ---------- Lancement ----------
    private async void OnRun(object sender, RoutedEventArgs e)
    {
        if (BuildJob() is not { } job || _running) return;
        Pause();
        var action = S.Action;
        _running = true;
        _cts = new CancellationTokenSource();
        RunBtn.IsEnabled = false;
        TimelinePanel.IsEnabled = OptionsPanel.IsEnabled = false;
        CancelBtn.Visibility = Visibility.Visible;
        ResultPanel.Visibility = Visibility.Collapsed;
        Progress.Visibility = Visibility.Visible;
        Progress.Value = 0;
        StatusText.Text = action switch
        {
            VideoAction.Compresser => "Compression en deux passes…",
            VideoAction.ExtraireLeSon => "Extraction du son…",
            VideoAction.Gif => "Création du GIF…",
            _ => "Découpe…",
        };
        try
        {
            var output = await Task.Run(() => VideoTools.RunAsync(action, job, p => Dispatcher.BeginInvoke(() => Progress.Value = p), _cts.Token));
            _lastOutput = output;
            string size = Format.Bytes(new FileInfo(output).Length);
            StatusText.Text = $"✓ {Path.GetFileName(output)} ({size})";
            ResultPanel.Visibility = Visibility.Visible;
            App.Tray.Notify("Vidéo prête", $"{Path.GetFileName(output)} ({size}). Cliquez pour l'afficher.", () => ShellUtil.ShowInFolder(output));
        }
        catch (OperationCanceledException) { StatusText.Text = "Annulé."; }
        catch (Exception ex)
        {
            Log.Error("Outils vidéo", ex);
            StatusText.Text = "✗ " + ex.Message;
        }
        finally
        {
            _running = false;
            _cts.Dispose();
            _cts = null;
            RunBtn.IsEnabled = true;
            TimelinePanel.IsEnabled = OptionsPanel.IsEnabled = true;
            CancelBtn.Visibility = Visibility.Collapsed;
            Progress.Visibility = Visibility.Collapsed;
        }
    }

    private void OnCancel(object sender, RoutedEventArgs e) => _cts?.Cancel();

    private void OnShowResult(object sender, RoutedEventArgs e) { if (_lastOutput is not null) ShellUtil.ShowInFolder(_lastOutput); }
    private void OnOpenResult(object sender, RoutedEventArgs e) { if (_lastOutput is not null) ShellUtil.OpenFile(_lastOutput); }

    private void OnCopyResult(object sender, RoutedEventArgs e)
    {
        if (_lastOutput is null) return;
        try
        {
            Clipboard.SetFileDropList([_lastOutput]);
            StatusText.Text = "Fichier copié : collez-le dans Discord, un e-mail ou l'Explorateur.";
        }
        catch (Exception ex) { Log.Error("Copie du fichier", ex); }
    }
}
