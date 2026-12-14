using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using ToolHub.Core;
using ToolHub.Features.Macros;
using DRect = System.Drawing.Rectangle;

namespace ToolHub.Features.Capture;

/// <summary>Capture vidéo d'une zone de l'écran avec FFmpeg (gdigrab), puis conversion en MP4, GIF, WebM ou MKV.</summary>
public sealed class RecordingService(CaptureSettings settings)
{
    private Process? _proc;
    private string? _temp;
    private RecordingFrame? _frame;
    private RecordingPanel? _panel;
    private VideoFormat _format;
    private DateTime _started;
    private AudioRecorder? _audio;
    private long _videoStartTs, _procStartTs;

    /// <summary>Instant (Stopwatch) où FFmpeg a commencé à filmer ; 0 si inconnu.</summary>
    internal long VideoStartTimestamp => Interlocked.Read(ref _videoStartTs);

    public bool IsRecording { get; private set; }
    public bool IsBusy { get; private set; }
    public string Status { get; private set; } = "";
    public event EventHandler? StateChanged;
    public event EventHandler<string>? Saved;

    public async Task ToggleAsync()
    {
        if (IsRecording) await StopAsync();
        else await StartAsync();
    }

    public Task StartAsync() => StartAsync(null);

    /// <summary>Démarre l'enregistrement ; sans zone fournie, l'utilisateur la choisit à l'écran.</summary>
    public async Task StartAsync(DRect? presetArea)
    {
        if (IsRecording || IsBusy) return;
        var ffmpeg = Ffmpeg.Find();
        if (ffmpeg is null)
        {
            SetStatus("Téléchargement de FFmpeg…", busy: true);
            ffmpeg = await Ffmpeg.EnsureAsync();
            SetStatus("", busy: false);
            if (ffmpeg is null) return;
            App.Tray.Notify("FFmpeg est prêt", "Relancez la capture vidéo pour choisir la zone à filmer.");
            return;
        }

        DRect area;
        if (presetArea is { } pa) area = pa;
        else
        {
            var sel = SelectionOverlay.Pick(PickMode.Region,
                "Choisissez la zone à filmer  •  Clic : fenêtre survolée  •  Espace : écran entier  •  Échap : annuler");
            if (sel is null) return;
            area = sel.Area;
        }
        // libx264 (yuv420p) exige des dimensions paires.
        area.Width -= area.Width % 2;
        area.Height -= area.Height % 2;
        if (area.Width < 16 || area.Height < 16) return;

        _format = settings.VideoFormat;
        int fps = _format == VideoFormat.Gif ? Math.Clamp(settings.GifFps, 5, 30) : Math.Clamp(settings.VideoFps, 10, 60);
        int crf = settings.VideoQuality switch { 0 => 30, 1 => 25, 3 => 15, _ => 20 };
        var baseName = $"rec_{DateTime.Now:yyyyMMdd_HHmmss}";
        _temp = Path.Combine(AppPaths.TempDir, baseName + ".mkv");
        var inv = CultureInfo.InvariantCulture;
        // -loglevel info : on a besoin de la ligne « Press [q] to stop » qui marque le vrai début du film (synchro du son).
        var args = string.Format(inv,
            "-hide_banner -nostats -loglevel info -f gdigrab -framerate {0} -draw_mouse {1} -offset_x {2} -offset_y {3} -video_size {4}x{5} -i desktop " +
            "-c:v libx264 -preset ultrafast -tune zerolatency -crf {6} -pix_fmt yuv420p -y \"{7}\"",
            fps, settings.RecordCursor ? 1 : 0, area.X, area.Y, area.Width, area.Height, crf, _temp);

        // Son : démarré juste avant la vidéo, recalé à la fin.
        _audio = null;
        _videoStartTs = 0;
        var audioMode = _format == VideoFormat.Gif ? AudioCapture.SansSon : settings.AudioSource;
        if (audioMode != AudioCapture.SansSon)
        {
            _audio = new AudioRecorder();
            _audio.Start(audioMode is AudioCapture.SonDuPc or AudioCapture.SonDuPcEtMicro,
                         audioMode is AudioCapture.Micro or AudioCapture.SonDuPcEtMicro, AppPaths.TempDir, baseName);
        }

        long procStartTs = Stopwatch.GetTimestamp();
        try
        {
            _proc = Process.Start(new ProcessStartInfo(ffmpeg, args)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardError = true,
            });
            _proc!.ErrorDataReceived += (_, e) =>
            {
                if (string.IsNullOrWhiteSpace(e.Data)) return;
                if (_videoStartTs == 0 && e.Data.StartsWith("Press [q]", StringComparison.Ordinal)) _videoStartTs = Stopwatch.GetTimestamp();
                else if (e.Data.Contains("rror", StringComparison.Ordinal) || e.Data.Contains("Invalid", StringComparison.Ordinal) || e.Data.Contains("failed", StringComparison.OrdinalIgnoreCase))
                    Log.Warn("ffmpeg : " + e.Data);
            };
            _proc.BeginErrorReadLine();
        }
        catch (Exception ex)
        {
            Log.Error("Démarrage de l'enregistrement", ex);
            _audio?.Dispose(); _audio = null;
            App.Tray.Notify("Enregistrement impossible", ex.Message, warning: true);
            return;
        }
        _procStartTs = procStartTs;

        _started = DateTime.Now;
        IsRecording = true;
        _frame = new RecordingFrame(area);
        _frame.Show();
        var hk = App.HotkeyText("capture.video");
        string sound = _audio is null ? "sans son"
            : _audio.SystemFile is not null && _audio.MicFile is not null ? "son du PC + micro"
            : _audio.SystemFile is not null ? "son du PC" : _audio.MicFile is not null ? "micro" : "sans son";
        _panel = new RecordingPanel($"Enregistrement • {sound}" + (hk.Length > 0 ? $" ({hk} pour arrêter)" : ""), excludeFromCapture: true);
        if (_audio is { Problems.Count: > 0 } a)
            App.Tray.Notify("Son indisponible", $"Impossible d'enregistrer : {string.Join(", ", a.Problems)}. La vidéo est enregistrée sans ce son.", warning: true);
        _panel.StopRequested += async (_, _) => await StopAsync();
        _panel.Show();
        SetStatus("Enregistrement en cours…", busy: false);

        // Si FFmpeg s'arrête tout seul (erreur), on nettoie.
        _ = Task.Run(async () =>
        {
            var p = _proc;
            if (p is null) return;
            await p.WaitForExitAsync();
            if (IsRecording && p == _proc)
                await Application.Current.Dispatcher.InvokeAsync(async () => await StopAsync());
        });
    }

    public async Task StopAsync()
    {
        if (!IsRecording) return;
        IsRecording = false;
        _panel?.Close(); _panel = null;
        _frame?.Close(); _frame = null;

        var p = _proc;
        _proc = null;
        if (p is not null)
        {
            try
            {
                if (!p.HasExited) { await p.StandardInput.WriteAsync("q"); await p.StandardInput.FlushAsync(); }
                var exited = await Task.Run(() => p.WaitForExit(10000));
                if (!exited) p.Kill(true);
            }
            catch (Exception ex) { Log.Error("Arrêt de FFmpeg", ex); }
            finally { p.Dispose(); }
        }

        // Fin du son, puis calcul du décalage entre le début du son et le début réel du film.
        var audio = _audio;
        _audio = null;
        var wavs = new List<string>();
        double offset = 0;
        if (audio is not null)
        {
            await Task.Run(audio.Stop);
            foreach (var w in new[] { audio.SystemFile, audio.MicFile })
                if (w is not null && File.Exists(w) && new FileInfo(w).Length > 1024) wavs.Add(w);
            long videoTs = Interlocked.Read(ref _videoStartTs);
            if (videoTs == 0) videoTs = _procStartTs + Stopwatch.Frequency / 4;   // repère introuvable : estimation
            offset = (videoTs - audio.StartTimestamp) / (double)Stopwatch.Frequency;
            Log.Info($"Vidéo : son recalé de {offset:0.000} s ({wavs.Count} piste(s)" + (Interlocked.Read(ref _videoStartTs) == 0 ? ", repère estimé)" : ")"));
        }

        if (_temp is null || !File.Exists(_temp) || new FileInfo(_temp).Length == 0)
        {
            DeleteQuietly(wavs);
            SetStatus("", false);
            App.Tray.Notify("Enregistrement vide", "FFmpeg n'a rien enregistré. Consultez le journal pour le détail.", warning: true);
            return;
        }

        var duration = DateTime.Now - _started;
        SetStatus(_format is VideoFormat.Gif or VideoFormat.WebM ? "Encodage en cours…" : "Finalisation…", busy: true);
        try
        {
            var output = OutputPath(_format);
            Directory.CreateDirectory(Path.GetDirectoryName(output)!);
            var inv = CultureInfo.InvariantCulture;
            // Entrées audio : on saute le début du son enregistré avant le film (ou on le retarde dans le cas inverse).
            string ain = "", amap = "";
            for (int i = 0; i < wavs.Count; i++)
                ain += offset >= 0
                    ? string.Format(inv, " -ss {0:0.000} -i \"{1}\"", offset, wavs[i])
                    : string.Format(inv, " -itsoffset {0:0.000} -i \"{1}\"", -offset, wavs[i]);
            if (wavs.Count == 1) amap = " -map 0:v -map 1:a";
            else if (wavs.Count == 2) amap = " -filter_complex \"[1:a][2:a]amix=inputs=2:duration=longest:normalize=0[a]\" -map 0:v -map \"[a]\"";
            bool sound = wavs.Count > 0 && _format != VideoFormat.Gif;
            string audioTail(string codec) => sound ? $" -c:a {codec} -shortest" : "";

            string? args = _format switch
            {
                VideoFormat.Mp4 => $"-hide_banner -loglevel error -i \"{_temp}\"{(sound ? ain + amap : "")} -c:v copy{audioTail("aac -b:a 160k")} -movflags +faststart -y \"{output}\"",
                VideoFormat.Mkv when sound => $"-hide_banner -loglevel error -i \"{_temp}\"{ain}{amap} -c:v copy{audioTail("aac -b:a 192k")} -y \"{output}\"",
                VideoFormat.WebM => $"-hide_banner -loglevel error -i \"{_temp}\"{(sound ? ain + amap : "")} -c:v libvpx-vp9 -crf 34 -b:v 0 -deadline realtime -cpu-used 8 -row-mt 1{audioTail("libopus -b:a 128k")} -y \"{output}\"",
                VideoFormat.Gif => string.Format(inv,
                    "-hide_banner -loglevel error -i \"{0}\" -vf \"fps={1},scale='min({2},iw)':-2:flags=lanczos,split[a][b];[a]palettegen=stats_mode=diff[p];[b][p]paletteuse=dither=bayer:bayer_scale=5:diff_mode=rectangle\" -loop 0 -y \"{3}\"",
                    _temp, Math.Clamp(settings.GifFps, 5, 30), Math.Max(160, settings.GifMaxWidth), output),
                _ => null,
            };
            if (args is null) File.Move(_temp, output, true);
            else
            {
                var (code, err) = await Ffmpeg.RunAsync(args);
                if (code != 0 || !File.Exists(output)) throw new Exception("FFmpeg : " + err.Trim());
            }
            App.Stats.Add(StatKeys.Videos);
            Saved?.Invoke(this, output);
            var size = Format.Bytes(new FileInfo(output).Length);
            App.Tray.Notify($"Vidéo enregistrée ({Format.Duration(duration)}, {size})", "Cliquez pour l'afficher dans l'Explorateur.",
                () => Process.Start("explorer.exe", $"/select,\"{output}\""));
        }
        catch (Exception ex)
        {
            Log.Error("Conversion de la vidéo", ex);
            App.Tray.Notify("Conversion impossible", "L'enregistrement brut est conservé : " + _temp, warning: true);
            _temp = null;
        }
        finally
        {
            if (_temp is not null && File.Exists(_temp)) try { File.Delete(_temp); } catch { }
            _temp = null;
            DeleteQuietly(wavs);
            SetStatus("", busy: false);
        }
    }

    private static void DeleteQuietly(IEnumerable<string> files)
    {
        foreach (var f in files) try { File.Delete(f); } catch { }
    }

    public void StopIfRunningForExit()
    {
        if (_proc is { HasExited: false } p)
        {
            try { p.StandardInput.Write("q"); p.WaitForExit(3000); } catch { }
        }
        try { _audio?.Dispose(); } catch { }
        _audio = null;
    }

    private string OutputPath(VideoFormat f)
    {
        var now = DateTime.Now;
        var folder = CaptureService.TargetFolder(settings.VideoFolder, settings.SortMode, now);
        var ext = f switch { VideoFormat.Gif => ".gif", VideoFormat.WebM => ".webm", VideoFormat.Mkv => ".mkv", _ => ".mp4" };
        return Format.UniquePath(Path.Combine(folder, $"Video_{now:yyyy-MM-dd_HH-mm-ss}{ext}"));
    }

    private void SetStatus(string s, bool busy)
    {
        Status = s;
        IsBusy = busy;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }
}

/// <summary>Cadre rouge autour de la zone filmée : transparent aux clics et invisible dans la vidéo.</summary>
public sealed class RecordingFrame : Window
{
    private readonly DRect _area;
    private const int Pad = 4;

    public RecordingFrame(DRect area)
    {
        _area = area;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        Left = -32000; Top = -32000; Width = 10; Height = 10;
        Content = new System.Windows.Controls.Border
        {
            BorderBrush = new SolidColorBrush(Color.FromRgb(239, 68, 68)),
            BorderThickness = new Thickness(2),
        };
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var src = (HwndSource)PresentationSource.FromVisual(this)!;
        src.AddHook((IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled) =>
        {
            if (msg == Native.WM_DPICHANGED) handled = true;
            return IntPtr.Zero;
        });
        Native.MakeClickThrough(src.Handle);
        Native.SetWindowDisplayAffinity(src.Handle, Native.WDA_EXCLUDEFROMCAPTURE);
        Native.SetWindowPos(src.Handle, Native.HWND_TOPMOST, _area.X - Pad, _area.Y - Pad, _area.Width + Pad * 2, _area.Height + Pad * 2,
            Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
    }
}
