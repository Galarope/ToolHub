using System.ComponentModel;
using System.Windows;
using System.Windows.Threading;
using ToolHub.Core;
using ToolHub.Features.AppUpdates;
using ToolHub.Features.AutoClicker;
using ToolHub.Features.Capture;
using ToolHub.Features.Cleaner;
using ToolHub.Features.ClipHistory;
using ToolHub.Features.ColorPicker;
using ToolHub.Features.Converter;
using ToolHub.Features.Dashboard;
using ToolHub.Features.DiskUsage;
using ToolHub.Features.Downloads;
using ToolHub.Features.Duplicates;
using ToolHub.Features.Macros;
using ToolHub.Features.Notes;
using ToolHub.Features.Ocr;
using ToolHub.Features.Optimizer;
using ToolHub.Features.Palette;
using ToolHub.Features.PdfTools;
using ToolHub.Features.PowerTimer;
using ToolHub.Features.Rename;
using ToolHub.Features.Video;
using ToolHub.Features.SettingsPage;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace ToolHub;

/// <summary>Raccourci global déclaré par un outil (affiché et modifiable dans les paramètres).</summary>
public sealed record HotkeyDef(string Id, string Label, string Group, Func<Hotkey> Get, Action<Hotkey> Set, Action Run);

public partial class App : Application
{
    public static AppSettings Settings { get; private set; } = null!;
    public static StatsService Stats { get; private set; } = null!;
    public static HotkeyManager Hotkeys { get; private set; } = null!;
    public static TrayService Tray { get; private set; } = null!;
    public static GameGuard Guard { get; private set; } = null!;
    public static AutoClickerService AutoClicker { get; private set; } = null!;
    public static MacroService Macros { get; private set; } = null!;
    public static CaptureService Capture { get; private set; } = null!;
    public static RecordingService Recorder { get; private set; } = null!;
    public static OcrService Ocr { get; private set; } = null!;
    public static ColorPickerService ColorPicker { get; private set; } = null!;
    public static NotesService Notes { get; private set; } = null!;
    public static DownloadSorterService Downloads { get; private set; } = null!;
    public static CleanerService Cleaner { get; private set; } = null!;
    public static ClipHistoryService ClipHistory { get; private set; } = null!;
    public static PowerTimerService PowerTimer { get; private set; } = null!;
    public static IReadOnlyList<NavEntry> NavEntries { get; private set; } = [];
    public static MainWindow Shell { get; private set; } = null!;
    public static UpdateService? Updates { get; private set; }
    public static List<HotkeyDef> HotkeyDefs { get; } = [];

    private Mutex? _mutex;
    private EventWaitHandle? _showEvent;
    private System.Windows.Controls.MenuItem? _trayAutoClicker, _trayDownloads, _trayPowerCancel;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        AppPaths.EnsureCreated();

        // Lancé sans droits (double-clic, menu clic droit de l'Explorateur) : ToolHub tourne toujours en administrateur,
        // on transmet donc la demande à l'instance en cours, ou on la démarre (une seule fenêtre UAC).
        if (!ShellBridge.IsElevated() && !ShellBridge.StayUnelevated(e.Args))
        {
            try { ShellBridge.ForwardFromUnelevated(e.Args); }
            catch (Exception ex) { Log.Error("Transmission à l'instance administrateur", ex); }
            Shutdown();
            return;
        }

        // Après une mise à jour : on attend que l'ancienne version ait fini de se fermer.
        UpdateService.WaitForPreviousInstance(e.Args);

        // Une seule instance : un deuxième lancement ramène simplement la fenêtre existante.
        bool selfTest = e.Args.Contains("--selftest");
        // Le test, ou une copie avec un dossier de données isolé (TOOLHUB_DATA), tourne à côté de l'instance normale.
        string suffix = ShellBridge.InstanceSuffix(selfTest);
        _mutex = new Mutex(true, ShellBridge.MutexName(suffix), out bool first);
        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\ToolHub.Show" + suffix);
        if (!first)
        {
            if (ShellBridge.HasAction(e.Args)) ShellBridge.WriteRequest(e.Args);
            else _showEvent.Set();
            Shutdown();
            return;
        }
        new Thread(() =>
        {
            while (_showEvent.WaitOne())
                Dispatcher.BeginInvoke(() => Shell?.ShowAndActivate());
        }) { IsBackground = true, Name = "SingleInstance" }.Start();

        DispatcherUnhandledException += OnUnhandled;
        AppDomain.CurrentDomain.UnhandledException += (_, ev) => Log.Error("Exception non gérée", ev.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, ev) => { Log.Error("Tâche non observée", ev.Exception); ev.SetObserved(); };

        Settings = AppSettings.Load();
        Stats = new StatsService();
        Log.Info($"Démarrage de ToolHub {typeof(App).Assembly.GetName().Version}");

        Hotkeys = new HotkeyManager();
        Guard = new GameGuard(Settings.GameGuard);
        Tray = new TrayService();
        AutoClicker = new AutoClickerService(Settings.AutoClicker, Guard);
        Macros = new MacroService(Guard);
        Capture = new CaptureService(Settings.Capture);
        Recorder = new RecordingService(Settings.Capture);
        Ocr = new OcrService(Settings.Ocr);
        ColorPicker = new ColorPickerService(Settings.ColorPicker);
        Notes = new NotesService();
        Downloads = new DownloadSorterService(Settings.Downloads);
        Cleaner = new CleanerService(Settings.Cleaner);
        ClipHistory = new ClipHistoryService(Settings.Clipboard);
        PowerTimer = new PowerTimerService(Settings.PowerTimer);

        var nav = BuildNavigation();
        NavEntries = nav;
        Shell = new MainWindow(nav);
        ApplyTheme();
        DeclareHotkeys();
        BuildTrayMenu();
        RegisterHotkeys();
        Macros.RegisterHotkeys();
        WatchHotkeySettings();

        Settings.General.PropertyChanged += OnGeneralChanged;
        AutoClicker.StateChanged += (_, _) => Dispatcher.BeginInvoke(UpdateTrayState);
        Downloads.StateChanged += (_, _) => Dispatcher.BeginInvoke(UpdateTrayState);
        Recorder.StateChanged += (_, _) => Dispatcher.BeginInvoke(UpdateTrayState);
        Macros.RunningChanged += (_, _) => Dispatcher.BeginInvoke(UpdateTrayState);
        PowerTimer.StateChanged += (_, _) => Dispatcher.BeginInvoke(UpdateTrayState);
        Tray.OpenRequested += (_, _) => Shell.ShowAndActivate();

        int st = Array.IndexOf(e.Args, "--selftest");
        if (st >= 0 && st + 1 < e.Args.Length)
        {
            SelfTest.Run(e.Args[st + 1]);
            return;
        }

        int pg = Array.IndexOf(e.Args, "--page");
        string page = pg >= 0 && pg + 1 < e.Args.Length && Shell.Keys.Contains(e.Args[pg + 1]) ? e.Args[pg + 1] : "dashboard";
        Shell.Navigate(page);
        bool afterUpdate = e.Args.Contains("--after-update");
        bool fromShell = e.Args.Contains("--from-shell") || ShellBridge.HasAction(e.Args);
        bool minimized = (e.Args.Contains("--minimized") || Settings.General.StartMinimized || fromShell) && !e.Args.Contains("--show");
        if (!minimized) Shell.Show();

        // Demandes du menu clic droit de l'Explorateur (celles de ce lancement, puis les suivantes).
        if (ShellBridge.HasAction(e.Args)) ShellActions.Handle(e.Args);
        ShellBridge.StartInbox(ShellActions.Handle);
        SyncExplorerMenu();

        Updates = new UpdateService();
        Updates.Ready += (builtAt, notes) =>
        {
            Shell.ShowUpdateBanner(builtAt, notes);
            if (!Shell.IsVisible)
                Tray.Notify("Nouvelle version de ToolHub prête", "Cliquez ici pour relancer ToolHub avec les changements.", ApplyUpdate);
        };
        Updates.Start();

        ClipHistory.Apply();
        Notes.RestoreOpenNotes();
        Notes.StartReminders();
        Downloads.ApplySettings();
        Cleaner.StartAutoCleanTimer();
        PowerTimer.Restore();
        ScheduleSoftwareUpdateCheck();
        UpdateTrayState();
        SyncStartupTask();

        var failed = Hotkeys.FailedNames.ToList();
        if (failed.Count > 0)
        {
            var labels = failed.Select(id => HotkeyDefs.FirstOrDefault(d => d.Id == id)?.Label ?? id);
            Tray.Notify("Raccourcis indisponibles", "Déjà utilisés par une autre application : " + string.Join(", ", labels) + ". Modifiez-les dans Paramètres.", () => { Shell.ShowAndActivate(); Shell.Navigate("settings"); }, warning: true);
        }
        else if (afterUpdate)
        {
            var notes = UpdateService.TakeAppliedNotes();
            Tray.Notify("ToolHub a été mis à jour", string.IsNullOrWhiteSpace(notes) ? "La nouvelle version est active." : notes.Trim());
        }
        else if (minimized && !fromShell)
        {
            Tray.Notify("ToolHub est prêt", "ToolHub tourne dans la zone de notification.");
        }
    }

    private static List<NavEntry> BuildNavigation() =>
    [
        new("dashboard", "Tableau de bord", SymbolRegular.DataBarVertical24, "Accueil", () => new DashboardPage()),
        new("autoclicker", "Auto-clicker", SymbolRegular.CursorClick24, "Automatisation", () => new AutoClickerPage()),
        new("macros", "Macros", SymbolRegular.Keyboard24, "Automatisation", () => new MacrosPage()),
        new("capture", "Captures d'écran", SymbolRegular.Screenshot24, "Écran", () => new CapturePage()),
        new("ocr", "Texte à l'écran (OCR)", SymbolRegular.ScanText24, "Écran", () => new OcrPage()),
        new("colorpicker", "Pipette", SymbolRegular.Eyedropper24, "Écran", () => new ColorPickerPage()),
        new("notes", "Notes rapides", SymbolRegular.Note24, "Écran", () => new NotesPage()),
        new("clipboard", "Presse-papiers", SymbolRegular.ClipboardPaste24, "Écran", () => new ClipHistoryPage()),
        new("cleaner", "Nettoyage", SymbolRegular.Broom24, "Fichiers", () => new CleanerPage()),
        new("downloads", "Tri des téléchargements", SymbolRegular.ArrowDownload24, "Fichiers", () => new DownloadsPage()),
        new("duplicates", "Doublons", SymbolRegular.DocumentCopy24, "Fichiers", () => new DuplicatesPage()),
        new("diskusage", "Espace disque", SymbolRegular.DataTreemap24, "Fichiers", () => new DiskUsagePage()),
        new("rename", "Renommage en lot", SymbolRegular.Rename24, "Fichiers", () => new RenamePage()),
        new("converter", "Convertisseur", SymbolRegular.ArrowSync24, "Images, PDF & vidéo", () => new ConverterPage()),
        new("optimizer", "Optimiseur & éditeur", SymbolRegular.ImageEdit24, "Images, PDF & vidéo", () => new OptimizerPage()),
        new("pdftools", "Outils PDF", SymbolRegular.DocumentPdf24, "Images, PDF & vidéo", () => new PdfToolsPage()),
        new("video", "Outils vidéo", SymbolRegular.VideoClip24, "Images, PDF & vidéo", () => new VideoToolsPage()),
        new("appupdates", "Mises à jour logiciels", SymbolRegular.ArrowCircleUp24, "Système", () => new AppUpdatesPage()),
        new("powertimer", "Minuteur d'arrêt", SymbolRegular.Power24, "Système", () => new PowerTimerPage()),
        new("settings", "Paramètres", SymbolRegular.Settings24, "", () => new SettingsPage()),
    ];

    // ---------- Raccourcis ----------
    private static void DeclareHotkeys()
    {
        var s = Settings;
        HotkeyDefs.Clear();
        HotkeyDefs.AddRange(
        [
            new("palette", "Palette de commandes", "Général", () => s.General.PaletteHotkey, v => s.General.PaletteHotkey = v, () => PaletteWindow.Toggle()),
            new("open", "Ouvrir ToolHub", "Général", () => s.General.OpenHubHotkey, v => s.General.OpenHubHotkey = v, () => Shell.ShowAndActivate()),
            new("autoclicker", "Auto-clicker : démarrer / arrêter", "Automatisation", () => s.AutoClicker.Hotkey, v => s.AutoClicker.Hotkey = v, () => AutoClicker.OnHotkey()),
            new("capture.region", "Capture d'une zone", "Captures", () => s.Capture.RegionHotkey, v => s.Capture.RegionHotkey = v, () => Capture.CaptureRegion()),
            new("capture.window", "Capture de la fenêtre active", "Captures", () => s.Capture.WindowHotkey, v => s.Capture.WindowHotkey = v, () => Capture.CaptureActiveWindow()),
            new("capture.full", "Capture de l'écran entier", "Captures", () => s.Capture.FullscreenHotkey, v => s.Capture.FullscreenHotkey = v, () => Capture.CaptureFullscreen()),
            new("capture.video", "Vidéo : démarrer / arrêter", "Captures", () => s.Capture.VideoHotkey, v => s.Capture.VideoHotkey = v, () => _ = Recorder.ToggleAsync()),
            new("capture.pin", "Épingler une zone à l'écran", "Captures", () => s.Capture.PinHotkey, v => s.Capture.PinHotkey = v, () => Capture.PinRegion()),
            new("ocr", "Copier le texte d'une zone (OCR)", "Écran", () => s.Ocr.Hotkey, v => s.Ocr.Hotkey = v, () => _ = Ocr.CaptureAndRecognizeAsync()),
            new("colorpicker", "Pipette", "Écran", () => s.ColorPicker.Hotkey, v => s.ColorPicker.Hotkey = v, () => ColorPicker.Pick()),
            new("clipboard", "Historique du presse-papiers", "Écran", () => s.Clipboard.Hotkey, v => s.Clipboard.Hotkey = v, () => ClipHistory.ShowPopup()),
            new("clipboard.plain", "Coller sans mise en forme", "Écran", () => s.Clipboard.PlainPasteHotkey, v => s.Clipboard.PlainPasteHotkey = v, () => ClipHistory.PastePlainCurrent()),
            new("notes.new", "Nouvelle note", "Notes", () => s.Notes.NewNoteHotkey, v => s.Notes.NewNoteHotkey = v, () => Notes.CreateNote(atCursor: true)),
            new("notes.toggle", "Afficher / masquer les notes", "Notes", () => s.Notes.ToggleNotesHotkey, v => s.Notes.ToggleNotesHotkey = v, () => Notes.ToggleAll()),
        ]);
    }

    public static void RegisterHotkeys()
    {
        foreach (var d in HotkeyDefs)
        {
            var def = d;
            Hotkeys.Set(def.Id, def.Get(), () => { Stats.Add(StatKeys.HotkeysUsed); def.Run(); });
        }
    }

    private static void WatchHotkeySettings()
    {
        PropertyChangedEventHandler h = (_, e) =>
        {
            if (e.PropertyName?.EndsWith("Hotkey") == true) RegisterHotkeys();
        };
        Settings.General.PropertyChanged += h;
        Settings.AutoClicker.PropertyChanged += h;
        Settings.Capture.PropertyChanged += h;
        Settings.Ocr.PropertyChanged += h;
        Settings.ColorPicker.PropertyChanged += h;
        Settings.Notes.PropertyChanged += h;
        Settings.Clipboard.PropertyChanged += h;
    }

    public static string HotkeyText(string id)
    {
        var d = HotkeyDefs.FirstOrDefault(x => x.Id == id);
        return d is null || d.Get().IsEmpty ? "" : d.Get().ToString();
    }

    // ---------- Zone de notification ----------
    private void BuildTrayMenu()
    {
        Tray.AddItem("Ouvrir ToolHub", SymbolRegular.Apps24, () => Shell.ShowAndActivate());
        Tray.AddItem("Palette de commandes", SymbolRegular.Search24, () => PaletteWindow.Toggle(), HotkeyText("palette"));
        Tray.AddSeparator();
        Tray.AddItem("Capturer une zone", SymbolRegular.Screenshot24, () => Capture.CaptureRegion());
        Tray.AddItem("Capturer l'écran entier", SymbolRegular.Desktop24, () => Capture.CaptureFullscreen());
        Tray.AddItem("Enregistrer une vidéo", SymbolRegular.Record24, () => _ = Recorder.ToggleAsync());
        Tray.AddItem("Épingler une zone à l'écran", SymbolRegular.Pin24, () => Capture.PinRegion());
        Tray.AddItem("Copier du texte (OCR)", SymbolRegular.ScanText24, () => _ = Ocr.CaptureAndRecognizeAsync());
        Tray.AddItem("Pipette", SymbolRegular.Eyedropper24, () => ColorPicker.Pick());
        Tray.AddItem("Nouvelle note", SymbolRegular.Note24, () => Notes.CreateNote(atCursor: true));
        Tray.AddItem("Historique du presse-papiers", SymbolRegular.ClipboardPaste24, () => ClipHistory.ShowPopup());
        Tray.AddSeparator();
        Tray.AddItem("Dossier des captures", SymbolRegular.FolderOpen24, () => ShellUtil.OpenFolder(Settings.Capture.Folder));
        Tray.AddItem("Dossier des vidéos", SymbolRegular.FolderOpen24, () => ShellUtil.OpenFolder(Settings.Capture.VideoFolder));
        Tray.AddSeparator();
        _trayAutoClicker = Tray.AddCheckItem("Auto-clicker actif", SymbolRegular.CursorClick24, () => AutoClicker.Toggle(fromUi: false));
        _trayDownloads = Tray.AddCheckItem("Tri des téléchargements", SymbolRegular.ArrowDownload24, () => Settings.Downloads.Enabled = !Settings.Downloads.Enabled);
        Tray.AddItem("Nettoyer maintenant", SymbolRegular.Broom24, () => _ = Cleaner.CleanSelectedAsync(notify: true));
        Tray.AddItem("Programmer l'arrêt du PC…", SymbolRegular.Power24, () => { Shell.ShowAndActivate(); Shell.Navigate("powertimer"); });
        _trayPowerCancel = Tray.AddItem("Annuler l'arrêt programmé", SymbolRegular.TimerOff24, () => PowerTimer.Cancel());
        Tray.AddSeparator();
        Tray.AddItem("Quitter", SymbolRegular.Dismiss24, Quit);
    }

    /// <summary>Menu, info-bulle et pastille de l'icône selon ce qui tourne (vidéo en rouge, auto-clicker ou macro en orange).</summary>
    internal void UpdateTrayState()
    {
        if (_trayAutoClicker != null) _trayAutoClicker.IsChecked = AutoClicker.IsRunning;
        if (_trayDownloads != null) _trayDownloads.IsChecked = Downloads.IsWatching;

        var running = Macros.Macros.Where(Macros.IsRunning).Select(m => m.Name).ToList();
        var active = new List<string>();
        if (Recorder.IsRecording) active.Add("enregistrement vidéo");
        if (AutoClicker.IsRunning) active.Add("auto-clicker en marche");
        if (running.Count == 1) active.Add($"macro « {running[0]} »");
        else if (running.Count > 1) active.Add($"{running.Count} macros en cours");
        var planned = PowerTimer.Summary;
        if (planned is not null) active.Add(planned);
        if (_trayPowerCancel != null)
        {
            _trayPowerCancel.Header = "Annuler : " + planned;
            _trayPowerCancel.Visibility = planned is null ? Visibility.Collapsed : Visibility.Visible;
        }
        Tray.SetTooltip(active.Count == 0 ? "ToolHub" : "ToolHub : " + string.Join(", ", active));
        Tray.SetBadge(Recorder.IsRecording ? TrayService.RecordingBadge
            : AutoClicker.IsRunning || running.Count > 0 ? TrayService.AutomationBadge
            : null);
    }

    // ---------- Thème et démarrage ----------
    /// <summary>Fond choisi pour les fenêtres ToolHub (principale, éditeur, dialogues).</summary>
    public static WindowBackdropType Backdrop => Settings.General.Backdrop switch
    {
        BackdropKind.MicaTeinte => WindowBackdropType.Tabbed,
        BackdropKind.Acrylique => WindowBackdropType.Acrylic,
        _ => WindowBackdropType.Mica,
    };

    /// <summary>Thème clair/sombre, couleur d'accentuation, fond des fenêtres et couleurs des catégories.</summary>
    public static void ApplyTheme()
    {
        var g = Settings.General;
        switch (g.Theme)
        {
            case ToolHub.Core.ThemeMode.Sombre: ApplicationThemeManager.Apply(ApplicationTheme.Dark, Backdrop, true); break;
            case ToolHub.Core.ThemeMode.Clair: ApplicationThemeManager.Apply(ApplicationTheme.Light, Backdrop, true); break;
            default: ApplicationThemeManager.ApplySystemTheme(true); break;
        }
        // Le thème vient de remettre l'accent de Windows : on applique celui choisi par-dessus.
        if (ThemePalette.TryParse(g.AccentColor, out var accent))
            ApplicationAccentColorManager.Apply(accent, ApplicationThemeManager.GetAppTheme());
        foreach (var w in Current.Windows.OfType<FluentWindow>())
        {
            w.WindowBackdropType = Backdrop;
            ApplicationThemeManager.Apply(w);
        }
        ThemePalette.Refresh();
    }

    private void OnGeneralChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(GeneralSettings.Theme) or nameof(GeneralSettings.AccentColor) or nameof(GeneralSettings.ColorfulIcons) or nameof(GeneralSettings.Backdrop):
                ApplyTheme(); break;
            case nameof(GeneralSettings.StartWithWindows): SyncStartupTask(); break;
            case nameof(GeneralSettings.ExplorerMenu): SyncExplorerMenu(); break;
        }
    }

    /// <summary>Vérification hebdomadaire des mises à jour de logiciels (winget), en arrière-plan, quelques minutes après le démarrage.</summary>
    private static void ScheduleSoftwareUpdateCheck()
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(3) };
        timer.Tick += async (_, _) =>
        {
            timer.Interval = TimeSpan.FromHours(6);
            var s = Settings.Updates;
            if (!s.AutoCheck || s.LastCheck is { } last && DateTime.Now - last < TimeSpan.FromDays(7)) return;
            if (Environment.GetEnvironmentVariable("TOOLHUB_DATA") is { Length: > 0 }) return; // copie de test
            try
            {
                var r = await WingetService.CheckAsync(s.IncludeUnknown);
                if (r.Error is not null) { Log.Warn("Vérification hebdomadaire winget : " + r.Error); return; }
                s.LastCheck = DateTime.Now;
                int n = r.Updates.Count(u => !u.IsIgnored);
                Log.Info($"Vérification hebdomadaire winget : {n} mise(s) à jour");
                if (n > 0)
                    Tray.Notify(n == 1 ? "1 logiciel peut être mis à jour" : $"{n} logiciels peuvent être mis à jour",
                        string.Join(", ", r.Updates.Where(u => !u.IsIgnored).Take(4).Select(u => u.Name)) + (n > 4 ? "…" : "") + "\nCliquez pour voir la liste.",
                        () => { Shell.ShowAndActivate(); Shell.Navigate("appupdates"); });
            }
            catch (Exception ex) { Log.Error("Vérification hebdomadaire winget", ex); }
        };
        timer.Start();
    }

    /// <summary>Menu clic droit : pas pour une copie de test (TOOLHUB_DATA), qui pointerait l'Explorateur vers elle.</summary>
    private static void SyncExplorerMenu()
    {
        if (Environment.GetEnvironmentVariable("TOOLHUB_DATA") is { Length: > 0 }) return;
        bool enabled = Settings.General.ExplorerMenu;
        Task.Run(() => ExplorerMenu.Sync(enabled));
    }

    private static void SyncStartupTask()
    {
        // Copie de test (TOOLHUB_DATA) : ne pas toucher à la vraie tâche de démarrage.
        if (Environment.GetEnvironmentVariable("TOOLHUB_DATA") is { Length: > 0 }) return;
        Task.Run(() =>
        {
            try
            {
                if (Settings.General.StartWithWindows) StartupManager.Enable();
                else if (StartupManager.IsEnabled()) StartupManager.Disable();
            }
            catch (Exception ex) { Log.Error("Tâche de démarrage", ex); }
        });
    }

    // ---------- Mise à jour ----------
    /// <summary>Remplace l'exe par la version du dossier update\ et relance ToolHub sur la même page.</summary>
    public static void ApplyUpdate()
    {
        bool visible = Shell.IsVisible && Shell.WindowState != WindowState.Minimized;
        string args = $"--page {Shell.CurrentKey}" + (visible ? " --show" : " --minimized");

        // 1. On range tout tant que l'exe est encore à sa place : une fois renommé, ce processus (fichier unique)
        //    ne peut plus charger de composant .NET depuis lui, et la fermeture normale de WPF échouait.
        SaveAndRelease();
        try { UpdateService.ApplyAndLaunch(args); }
        catch (Exception ex)
        {
            // L'ancien exe a été remis en place : fermeture normale.
            Log.Error("Mise à jour", ex);
            MessageBox.Show("La mise à jour n'a pas pu être appliquée : " + ex.Message + "\n\nToolHub va se fermer : relancez-le.",
                "ToolHub", MessageBoxButton.OK, MessageBoxImage.Warning);
            Shell?.CloseForReal();
            Current.Shutdown();
            return;
        }
        // 2. Nouvelle version lancée (elle attend la fin de ce processus) : arrêt immédiat, sans rien charger de plus.
        Log.Info("Mise à jour appliquée, relance de ToolHub");
        System.Diagnostics.Process.GetCurrentProcess().Kill();
    }

    // ---------- Sortie ----------
    public static void Quit()
    {
        // Quitter annule l'arrêt programmé ; une mise à jour le garde (ApplyUpdate ne passe pas par ici).
        PowerTimer?.Cancel(notify: false);
        SaveAndRelease();
        Shell?.CloseForReal();
        Current.Shutdown();
    }

    /// <summary>Arrête les outils, enregistre tout et libère l'icône, les raccourcis et les surveillances.</summary>
    private static void SaveAndRelease()
    {
        try
        {
            AutoClicker.Stop();
            Macros.StopAll();
            Recorder.StopIfRunningForExit();
            Notes.SaveNow();
            Downloads.Dispose();
            ClipHistory?.Dispose();
            ShellBridge.StopInbox();
            Settings.Flush();
            Stats.Dispose();
            Tray.Dispose();
            Hotkeys.Dispose();
            Updates?.Dispose();
        }
        catch (Exception ex) { Log.Error("Fermeture", ex); }
    }

    private void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error("Erreur dans l'interface", e.Exception);
        e.Handled = true;
        try { Tray?.Notify("Une erreur est survenue", e.Exception.Message, warning: true); } catch { }
    }
}
