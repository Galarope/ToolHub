using System.Diagnostics;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ToolHub.Features.Capture;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace ToolHub.Core;

/// <summary>
/// Test de fumée interne (argument --selftest &lt;dossier&gt;) : ouvre chaque page, capture un PNG,
/// relève les erreurs de liaison WPF et d'ouverture, puis quitte.
/// </summary>
internal static partial class SelfTest
{
    private sealed class BindingErrors : TraceListener
    {
        public readonly List<string> Items = [];
        public override void Write(string? message) { }
        public override void WriteLine(string? message) { if (message != null) lock (Items) Items.Add(message); }
    }

    public static async void Run(string outDir)
    {
        var report = new StringBuilder();
        var bindings = new BindingErrors();
        PresentationTraceSources.Refresh();
        PresentationTraceSources.DataBindingSource.Listeners.Add(bindings);
        PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Error;
        Directory.CreateDirectory(outDir);
        long logStart = File.Exists(AppPaths.LogFile) ? new FileInfo(AppPaths.LogFile).Length : 0;

        var shell = App.Shell;
        shell.Width = 1280; shell.Height = 820;
        shell.ShowAndActivate();

        // Macro de démonstration avec tous les types d'étapes (vérifie les éditeurs en ligne).
        var demo = new ToolHub.Features.Macros.Macro { Name = "Test des étapes", StepDelayMs = 50, RepeatCount = 3 };
        foreach (var t in Enum.GetValues<ToolHub.Features.Macros.MacroStepType>())
            demo.Steps.Add(new ToolHub.Features.Macros.MacroStep { Type = t, X = 640, Y = 360, UseCurrentPosition = t != ToolHub.Features.Macros.MacroStepType.Clic, Text = "Bonjour", Combo = new Hotkey(System.Windows.Input.ModifierKeys.Control, System.Windows.Input.Key.C) });
        App.Macros.Macros.Insert(0, demo);

        foreach (var key in shell.Keys)
        {
            int before = bindings.Items.Count;
            try
            {
                shell.Navigate(key);
                await Settle();
                if (shell.CurrentPage is System.Windows.Controls.TextBlock tb && tb.Text.StartsWith("Erreur"))
                    report.AppendLine($"[PAGE] {key} : {tb.Text}");
                Snap(shell, Path.Combine(outDir, key + ".png"));
                if (shell.CurrentPage is ToolHub.Features.Macros.MacrosPage mp && mp.StepList.Items.Count > 0)
                {
                    mp.StepList.ScrollIntoView(mp.StepList.Items[^1]);
                    await Settle();
                    Snap(shell, Path.Combine(outDir, key + "-bas.png"));
                }
            }
            catch (Exception ex) { report.AppendLine($"[EXC] {key} : {ex}"); }
            lock (bindings.Items)
                foreach (var b in bindings.Items.Skip(before)) report.AppendLine($"[BIND] {key} : {b}");
        }

        // Thème clair sur quelques pages.
        ApplicationThemeManager.Apply(ApplicationTheme.Light, WindowBackdropType.Mica, true);
        ApplicationThemeManager.Apply(shell);
        foreach (var key in new[] { "dashboard", "cleaner", "settings" })
        {
            shell.Navigate(key);
            await Settle();
            Snap(shell, Path.Combine(outDir, key + "-light.png"));
        }
        ApplicationThemeManager.Apply(ApplicationTheme.Dark, WindowBackdropType.Mica, true);

        // Éditeur d'images.
        try
        {
            var src = new RenderTargetBitmap(640, 400, 96, 96, PixelFormats.Pbgra32);
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRectangle(new LinearGradientBrush(Colors.SteelBlue, Colors.MediumPurple, 30), null, new Rect(0, 0, 640, 400));
                dc.DrawEllipse(Brushes.White, null, new Point(320, 200), 80, 80);
            }
            src.Render(dv);
            var ed = new ImageEditorWindow(src) { Width = 1100, Height = 720 };
            ed.Show();
            await Settle();
            Snap(ed, Path.Combine(outDir, "editor.png"));
            // Réglages en direct : l'aperçu doit changer sans « Appliquer », les curseurs rester en place.
            ed.SaturationSlider.Value = -100;
            ed.BrightnessSlider.Value = 30;
            await Settle();
            Snap(ed, Path.Combine(outDir, "editor-adjust.png"));
            report.AppendLine(ed.SaturationSlider.Value == -100 && ed.BrightnessSlider.Value == 30 && ed.Picture.Source is not null
                ? "[EDITEUR OK] réglages en direct, curseurs conservés" : "[EDITEUR KO] curseurs remis à zéro");
            // Pas de boîte « Enregistrer ? » pendant le test.
            const System.Reflection.BindingFlags priv = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
            typeof(ImageEditorWindow).GetMethod("FlushAdjustHistory", priv)!.Invoke(ed, null);
            typeof(ImageEditorWindow).GetField("_dirty", priv)!.SetValue(ed, false);
            ed.Close();
        }
        catch (Exception ex) { report.AppendLine($"[EXC] editor : {ex}"); }

        // OCR (API Windows Runtime) sur un texte rendu.
        try
        {
            var img = new RenderTargetBitmap(600, 90, 96, 96, PixelFormats.Pbgra32);
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, 600, 90));
                dc.DrawText(new FormattedText("Bonjour ToolHub 2026", System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                    new Typeface("Segoe UI"), 40, Brushes.Black, 1.0), new Point(16, 16));
            }
            img.Render(dv);
            var text = await App.Ocr.RecognizeAsync(img);
            report.AppendLine(text.Contains("ToolHub") ? $"[OCR OK] {text.Trim()}" : $"[OCR KO] « {text} »");
        }
        catch (Exception ex) { report.AppendLine($"[EXC] ocr : {ex}"); }

        // Capture réelle de l'écran + overlay de sélection (zone et pipette), fermé automatiquement.
        // Optionnel (TOOLHUB_SELFTEST_SCREEN=1) : l'overlay recouvre l'écran quelques secondes.
        if (Environment.GetEnvironmentVariable("TOOLHUB_SELFTEST_SCREEN") == "1")
        try
        {
            var full = ScreenCapture.CaptureVirtualScreen();
            var px = ImageUtil.GetPixels(full, out _);
            bool allBlack = true;
            for (int i = 0; i < px.Length; i += 4 * 97) if (px[i] > 8 || px[i + 1] > 8 || px[i + 2] > 8) { allBlack = false; break; }
            ImageUtil.Save(full, Path.Combine(outDir, "screen.png"));
            report.AppendLine(allBlack ? $"[CAPTURE KO] image noire {full.PixelWidth}x{full.PixelHeight}" : $"[CAPTURE OK] {full.PixelWidth}x{full.PixelHeight}");

            foreach (var mode in new[] { PickMode.Region, PickMode.Color })
            {
                var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1200) };
                timer.Tick += (_, _) =>
                {
                    timer.Stop();
                    var ov = Application.Current.Windows.OfType<SelectionOverlay>().FirstOrDefault();
                    if (ov is null) { report.AppendLine($"[OVERLAY KO] {mode} : fenêtre introuvable"); return; }
                    try { Snap(ov, Path.Combine(outDir, $"overlay-{mode}.png")); } catch (Exception ex) { report.AppendLine($"[EXC] overlay snap : {ex.Message}"); }
                    ov.Close();
                };
                timer.Start();
                var r = SelectionOverlay.Pick(mode);
                report.AppendLine($"[OVERLAY OK] {mode} (résultat {(r is null ? "annulé" : "?")})");
            }
        }
        catch (Exception ex) { report.AppendLine($"[EXC] capture : {ex}"); }

        // Vidéo avec son (TOOLHUB_SELFTEST_VIDEO=1) : petite zone filmée, bip discret joué pendant l'enregistrement,
        // puis vérification de la piste audio et du calage du bip.
        if (Environment.GetEnvironmentVariable("TOOLHUB_SELFTEST_VIDEO") == "1")
        try
        {
            var cs = App.Settings.Capture;
            cs.VideoFolder = Path.Combine(outDir, "videos");
            cs.VideoFormat = VideoFormat.Mp4;
            cs.SortMode = DateSortMode.Aucun;
            cs.AudioSource = AudioCapture.SonDuPc;
            string? saved = null;
            App.Recorder.Saved += (_, p) => saved = p;
            await App.Recorder.StartAsync(new System.Drawing.Rectangle(0, 0, 320, 240));
            await Task.Delay(1500);
            long toneTs = System.Diagnostics.Stopwatch.GetTimestamp();
            var tone = new NAudio.Wave.SampleProviders.SignalGenerator(48000, 2) { Gain = 0.05, Frequency = 660, Type = NAudio.Wave.SampleProviders.SignalGeneratorType.Sin };
            using (var output = new NAudio.Wave.WasapiOut())
            {
                output.Init(new NAudio.Wave.SampleProviders.SampleToWaveProvider(new NAudio.Wave.SampleProviders.OffsetSampleProvider(tone) { TakeSamples = 48000 * 2 }));
                output.Play();
                await Task.Delay(1300);
            }
            await Task.Delay(1000);
            long videoTs = App.Recorder.VideoStartTimestamp;
            await App.Recorder.StopAsync();
            if (saved is null) report.AppendLine("[VIDEO KO] aucun fichier produit");
            else
            {
                var (_, info) = await ToolHub.Features.Capture.Ffmpeg.RunAsync($"-hide_banner -i \"{saved}\" -map 0:a -af bandpass=f=660:width_type=h:w=30,bandpass=f=660:width_type=h:w=30,silencedetect=n=-40dB:d=0.15 -f null -");
                bool hasAudio = info.Contains("Audio:");
                var firstSound = System.Text.RegularExpressions.Regex.Match(info, @"silence_end: ([\d.]+)").Groups[1].Value;
                double expected = videoTs == 0 ? double.NaN : (toneTs - videoTs) / (double)System.Diagnostics.Stopwatch.Frequency;
                report.AppendLine(hasAudio
                    ? $"[VIDEO OK] piste audio présente, bip de 660 Hz entendu à {firstSound} s (attendu ≈ {expected:0.000} s)"
                    : "[VIDEO KO] pas de piste audio");
            }
            shell.Navigate("capture");
            await Settle(); await Task.Delay(1500); await Settle();
            Snap(shell, Path.Combine(outDir, "capture-video.png"));
        }
        catch (Exception ex) { report.AppendLine($"[EXC] vidéo : {ex}"); }

        // Chaîne image → WebP / ICO / PDF (PDFsharp) → PNG (Windows.Data.Pdf).
        try
        {
            var dir = Path.Combine(outDir, "conv");
            Directory.CreateDirectory(dir);
            var png = Path.Combine(outDir, "editor.png");
            ToolHub.Features.Converter.ConversionEngine.ConvertImage(png, Path.Combine(dir, "a.webp"), ToolHub.Features.Converter.TargetFormat.WebP, 85);
            ToolHub.Features.Converter.ConversionEngine.ConvertImage(png, Path.Combine(dir, "a.ico"), ToolHub.Features.Converter.TargetFormat.Ico, 85);
            var pdf = Path.Combine(dir, "a.pdf");
            ToolHub.Features.Converter.ConversionEngine.ImagesToPdf([png], pdf, true);
            var pages = await ToolHub.Features.Converter.ConversionEngine.PdfToImagesAsync(pdf, dir, ToolHub.Features.Converter.TargetFormat.Png, 90, 100, CancellationToken.None);
            report.AppendLine($"[CONV OK] webp {new FileInfo(Path.Combine(dir, "a.webp")).Length} o, ico {new FileInfo(Path.Combine(dir, "a.ico")).Length} o, pdf {new FileInfo(pdf).Length} o, {pages.Count} page(s) rendue(s)");
        }
        catch (Exception ex) { report.AppendLine($"[EXC] conversion : {ex}"); }

        await TestRename(outDir, report);
        await TestVideoTools(outDir, report);
        await TestShellActions(outDir, report);
        await TestPalette(outDir, report);
        await TestClipHistory(outDir, report);
        await TestPdfTools(outDir, report);
        await TestWinget(outDir, report);
        await TestPins(outDir, report);
        await TestReminders(outDir, report);
        await TestAppearance(outDir, report);
        await TestMenuAndTray(outDir, report);
        await TestPowerTimer(outDir, report);

        // Erreurs attrapées par le gestionnaire global pendant le test (invisibles autrement).
        try
        {
            using var fs = new FileStream(AppPaths.LogFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            fs.Seek(Math.Min(logStart, fs.Length), SeekOrigin.Begin);
            var tail = new StreamReader(fs, Encoding.UTF8).ReadToEnd();
            foreach (var l in tail.Split('\n').Where(l => l.Contains("Erreur dans l'interface") || l.Contains("Exception non gérée") || l.Contains("Tâche non observée")))
                report.AppendLine("[EXC] journal : " + l.Trim());
        }
        catch (Exception ex) { report.AppendLine("[EXC] lecture du journal : " + ex.Message); }

        bool ok = !report.ToString().Split('\n').Any(l => l.StartsWith("[EXC") || l.StartsWith("[PAGE") || l.StartsWith("[BIND") || l.StartsWith("[OCR KO") || l.StartsWith("[CAPTURE KO") || l.StartsWith("[OVERLAY KO") || l.StartsWith("[EDITEUR KO") || l.StartsWith("[VIDEO KO") || l.Contains(" KO]"));
        report.Insert(0, ok ? "OK\n" : "PROBLÈMES\n");
        File.WriteAllText(Path.Combine(outDir, "report.txt"), report.ToString());
        App.Quit();
    }

    private static string[] MakeFiles(string dir, params string[] names)
    {
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
        Directory.CreateDirectory(dir);
        return names.Select(n => { var p = Path.Combine(dir, n); File.WriteAllText(p, n); return p; }).ToArray();
    }

    private static string Names(string dir) => string.Join(", ", Directory.GetFiles(dir).Select(Path.GetFileName).Order(StringComparer.OrdinalIgnoreCase));

    /// <summary>Renommage en lot : modèle et tri naturel, doublons, échange de deux noms, annulation.</summary>
    private static async Task TestRename(string outDir, StringBuilder report)
    {
        try
        {
            var dir = Path.Combine(outDir, "rename");
            var files = MakeFiles(dir, "b.txt", "a.txt", "IMG_10.JPG", "IMG_2.JPG", "garder.md");
            var s = new RenameSettings { Template = "photo {n}", Sort = RenameSort.Nom, LowerExtension = true };
            var items = ToolHub.Features.Rename.RenameEngine.Sorted(files.Take(4).Select((f, i) => new ToolHub.Features.Rename.RenameItem(f, i)), s.Sort);
            ToolHub.Features.Rename.RenameEngine.Compute(items, s);
            string preview = string.Join(", ", items.Select(i => $"{i.OriginalName}→{i.NewName}"));
            const string expected = "a.txt→photo 1.txt, b.txt→photo 2.txt, IMG_2.JPG→photo 3.jpg, IMG_10.JPG→photo 4.jpg";
            var moves = ToolHub.Features.Rename.RenameEngine.Apply(items);
            string after = Names(dir);
            ToolHub.Features.Rename.RenameEngine.Undo(moves);
            string undone = Names(dir);

            // Même nom pour tous : suffixes « (2) », « (3) ».
            var same = new RenameSettings { Template = "same", Sort = RenameSort.Nom };
            var dupItems = ToolHub.Features.Rename.RenameEngine.Sorted(Directory.GetFiles(dir, "*.txt").Select((f, i) => new ToolHub.Features.Rename.RenameItem(f, i)), same.Sort);
            ToolHub.Features.Rename.RenameEngine.Compute(dupItems, same);
            string dups = string.Join(", ", dupItems.Select(i => i.NewName));

            // Échange a.txt ↔ b.txt (passage par des noms temporaires).
            var swap = Directory.GetFiles(dir, "?.txt").Order().Select((f, i) => new ToolHub.Features.Rename.RenameItem(f, i)).ToList();
            swap[0].NewName = "b.txt"; swap[0].Changed = true;
            swap[1].NewName = "a.txt"; swap[1].Changed = true;
            ToolHub.Features.Rename.RenameEngine.Apply(swap);
            bool swapped = File.ReadAllText(Path.Combine(dir, "a.txt")) == "b.txt" && File.ReadAllText(Path.Combine(dir, "b.txt")) == "a.txt";

            // Caractères interdits et regex invalide.
            var bad = new RenameSettings { Template = "a:b?{nom}", Search = "(", UseRegex = true };
            var badItems = new[] { new ToolHub.Features.Rename.RenameItem(Path.Combine(dir, "garder.md"), 0) };
            ToolHub.Features.Rename.RenameEngine.Compute(badItems, bad);
            bool regexErr = badItems[0].IsError;
            bad.UseRegex = false; bad.Search = "";
            ToolHub.Features.Rename.RenameEngine.Compute(badItems, bad);
            string sanitized = badItems[0].NewName;

            bool ok = preview == expected && after == "garder.md, photo 1.txt, photo 2.txt, photo 3.jpg, photo 4.jpg"
                && undone == "a.txt, b.txt, garder.md, IMG_10.JPG, IMG_2.JPG" && dups == "same.txt, same (2).txt"
                && swapped && regexErr && sanitized == "abgarder.md";
            report.AppendLine(ok ? $"[RENAME OK] {preview} ; doublons : {dups} ; échange ok ; nettoyé : {sanitized}"
                : $"[RENAME KO] aperçu « {preview} » après « {after} » annulé « {undone} » doublons « {dups} » échange {swapped} regex {regexErr} nettoyé « {sanitized} »");

            // Page avec ces fichiers (aperçu visible).
            App.Settings.Rename.Template = "{date} - {nom}";
            App.Shell.Navigate("rename");
            (App.Shell.CurrentPage as ToolHub.Features.Rename.RenamePage)?.LoadFromShell([dir]);
            await Settle(); await Task.Delay(800); await Settle();
            Snap(App.Shell, Path.Combine(outDir, "rename-loaded.png"));
            App.Settings.Rename.Template = "{nom}";
        }
        catch (Exception ex) { report.AppendLine($"[EXC] renommage : {ex}"); }
    }

    /// <summary>Couper (précis et rapide), compresser sous une taille, extraire le son, GIF, sur une vidéo générée.</summary>
    private static async Task TestVideoTools(string outDir, StringBuilder report)
    {
        if (Ffmpeg.Find() is null) { report.AppendLine("[VIDEO-OUTILS] ignoré : FFmpeg absent"); return; }
        try
        {
            var dir = Path.Combine(outDir, "videotools");
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            Directory.CreateDirectory(dir);
            var src = Path.Combine(dir, "source.mp4");
            var (code, err) = await Ffmpeg.RunAsync($"-hide_banner -y -f lavfi -i testsrc2=size=1280x720:rate=60 -f lavfi -i sine=frequency=440:sample_rate=48000 -t 8 -c:v libx264 -preset veryfast -crf 16 -pix_fmt yuv420p -c:a aac -b:a 192k -shortest \"{src}\"");
            if (code != 0) { report.AppendLine("[VIDEO-OUTILS KO] génération : " + err); return; }
            var info = await ToolHub.Features.Video.VideoTools.ProbeAsync(src);
            var sb = new StringBuilder($"source {info.Width}x{info.Height} {info.Fps} i/s {info.Duration.TotalSeconds:0.0} s son {info.AudioCodec}, {new FileInfo(src).Length / 1000} Ko");
            bool ok = info.Width == 1280 && info.Height == 720 && Math.Abs(info.Fps - 60) < 0.1 && Math.Abs(info.Duration.TotalSeconds - 8) < 0.2 && info.HasAudio;

            async Task<(string path, ToolHub.Features.Video.MediaInfo? info)> Do(VideoAction a, ToolHub.Features.Video.VideoJob job)
            {
                var sw = Stopwatch.StartNew();
                double last = 0;
                var path = await ToolHub.Features.Video.VideoTools.RunAsync(a, job, p => last = p, CancellationToken.None);
                var outInfo = a == VideoAction.Gif ? null : await ToolHub.Features.Video.VideoTools.ProbeAsync(path);
                sb.Append($" | {a} → {Path.GetFileName(path)} {new FileInfo(path).Length / 1000} Ko" + (outInfo is null ? "" : $" {outInfo.Duration.TotalSeconds:0.00} s {outInfo.Width}x{outInfo.Height}") + $" en {sw.Elapsed.TotalSeconds:0.0} s, progression {last:0.00}");
                return (path, outInfo);
            }
            var range = new ToolHub.Features.Video.VideoJob { Input = src, Info = info, Start = TimeSpan.FromSeconds(2), End = TimeSpan.FromSeconds(5) };
            var cut = await Do(VideoAction.Couper, range);
            ok &= Math.Abs(cut.info!.Duration.TotalSeconds - 3) < 0.15 && cut.info.HasAudio;
            var fast = await Do(VideoAction.Couper, new ToolHub.Features.Video.VideoJob { Input = src, Info = info, Start = TimeSpan.FromSeconds(2), End = TimeSpan.FromSeconds(5), FastCut = true, Mute = true });
            ok &= !fast.info!.HasAudio && fast.info.Duration.TotalSeconds is > 2.9 and < 6; // part de l'image clé précédente
            // 0,4 Mo pour 8 s : débit bas, image réduite.
            var small = await Do(VideoAction.Compresser, new ToolHub.Features.Video.VideoJob { Input = src, Info = info, TargetMb = 0.4 });
            long smallSize = new FileInfo(small.path).Length;
            ok &= smallSize <= ToolHub.Features.Video.VideoTools.TargetBytes(0.4) && smallSize > ToolHub.Features.Video.VideoTools.TargetBytes(0.4) * 0.6 && small.info!.Height < 720;
            var audio = await Do(VideoAction.ExtraireLeSon, range);
            ok &= audio.info is { HasAudio: true, HasVideo: false } && Path.GetExtension(audio.path) == ".mp3";
            var gif = await Do(VideoAction.Gif, range with { GifFps = 10, GifWidth = 320 });
            ok &= new FileInfo(gif.path).Length > 1000;
            // Trop long pour la taille : refus clair avant de lancer FFmpeg.
            try { ToolHub.Features.Video.VideoTools.PlanCompression(info, TimeSpan.FromHours(2), 1, false); ok = false; sb.Append(" | plan 2 h / 1 Mo accepté !"); }
            catch (InvalidOperationException ex) { sb.Append(" | refus attendu : " + ex.Message); }
            // Déjà sous la taille visée : pas de réencodage qui ferait grossir le fichier.
            try { await ToolHub.Features.Video.VideoTools.RunAsync(VideoAction.Compresser, new ToolHub.Features.Video.VideoJob { Input = src, Info = info, TargetMb = 50 }, null, CancellationToken.None); ok = false; sb.Append(" | 7,8 Mo → 50 Mo réencodé !"); }
            catch (InvalidOperationException ex) { sb.Append(" | " + ex.Message); }
            // Extrait de 3 s visé à 50 Mo : débit plafonné à celui de la source.
            var capped = ToolHub.Features.Video.VideoTools.PlanCompression(info, TimeSpan.FromSeconds(3), 50, false, ToolHub.Features.Video.VideoTools.SourceKbps(src, info));
            ok &= capped.VideoKbps < 9000;
            sb.Append($" | plafond source : {capped.VideoKbps} kb/s");
            report.AppendLine((ok ? "[VIDEO-OUTILS OK] " : "[VIDEO-OUTILS KO] ") + sb);

            App.Shell.Navigate("video");
            if (App.Shell.CurrentPage is ToolHub.Features.Video.VideoToolsPage page)
            {
                await page.OpenAsync(src);
                await Settle(); await Task.Delay(1500); await Settle();
                Snap(App.Shell, Path.Combine(outDir, "video-loaded.png"));
                App.Settings.VideoTools.Action = VideoAction.Compresser;
                await Settle();
                Snap(App.Shell, Path.Combine(outDir, "video-compress.png"));
                App.Settings.VideoTools.Action = VideoAction.Couper;
            }
        }
        catch (Exception ex) { report.AppendLine($"[EXC] outils vidéo : {ex}"); }
    }

    /// <summary>Demandes du menu clic droit : plusieurs lancements (un par fichier) regroupés en une seule action.</summary>
    private static async Task TestShellActions(string outDir, StringBuilder report)
    {
        try
        {
            var files = MakeFiles(Path.Combine(outDir, "shell"), "un.txt", "deux.txt", "trois.txt");
            ShellBridge.StartInbox(ShellActions.Handle);
            App.Shell.Navigate("dashboard");
            foreach (var f in files)
            {
                ShellBridge.WriteRequest(["--action", "rename", f]);
                await Task.Delay(120);
            }
            await Task.Delay(2000);
            await Settle();
            var page = App.Shell.CurrentPage as ToolHub.Features.Rename.RenamePage;
            int count = page?.FileList.Items.Count ?? -1;
            Snap(App.Shell, Path.Combine(outDir, "shell-rename.png"));
            report.AppendLine(App.Shell.CurrentKey == "rename" && count == 3
                ? "[SHELL OK] 3 demandes « renommer » reçues par la boîte de réception, regroupées sur la page Renommage"
                : $"[SHELL KO] page « {App.Shell.CurrentKey} », {count} fichier(s)");
        }
        catch (Exception ex) { report.AppendLine($"[EXC] demandes de l'Explorateur : {ex}"); }
    }

    private static async Task Settle()
    {
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        await Task.Delay(700);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
    }

    private static void Snap(Window w, string file)
    {
        if (w.Content is not FrameworkElement root) return;
        var dpi = VisualTreeHelper.GetDpi(w);
        int width = (int)(root.ActualWidth * dpi.DpiScaleX), height = (int)(root.ActualHeight * dpi.DpiScaleY);
        if (width <= 0 || height <= 0) return;
        var rtb = new RenderTargetBitmap(width, height, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        // Fond opaque (Mica n'est pas capturé par RenderTargetBitmap).
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            var bg = Application.Current.TryFindResource("ApplicationBackgroundBrush") as Brush ?? Brushes.Black;
            dc.DrawRectangle(bg, null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
        }
        rtb.Render(dv);
        rtb.Render(root);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(file);
        enc.Save(fs);
    }
}
