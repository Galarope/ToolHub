using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using ToolHub.Core;
using Wpf.Ui.Controls;

namespace ToolHub.Features.Dashboard;

public sealed record StatTile(SymbolRegular Icon, string Category, string Label, string Value, string? Detail = null);
public sealed record MeterRow(string Name, string Detail, double Fraction, long Count = 0);
public sealed record StateRow(SymbolRegular Icon, string Label, string Value);

public sealed partial class DashboardViewModel : ObservableObject
{
    private static readonly CultureInfo Fr = new("fr-FR");

    [ObservableProperty] private string _greeting = "";
    [ObservableProperty] private string _subGreeting = "";
    [ObservableProperty] private List<StatTile> _tiles = [];
    [ObservableProperty] private List<BarPoint> _activity = [];
    [ObservableProperty] private string _activityTotal = "";
    [ObservableProperty] private List<MeterRow> _topTools = [];
    [ObservableProperty] private List<MeterRow> _drives = [];
    [ObservableProperty] private List<StateRow> _states = [];

    private static readonly Dictionary<string, string> ToolNames = new()
    {
        ["dashboard"] = "Tableau de bord", ["autoclicker"] = "Auto-clicker", ["macros"] = "Macros", ["capture"] = "Captures d'écran",
        ["ocr"] = "OCR", ["colorpicker"] = "Pipette", ["notes"] = "Notes", ["cleaner"] = "Nettoyage", ["downloads"] = "Téléchargements",
        ["duplicates"] = "Doublons", ["diskusage"] = "Espace disque", ["converter"] = "Convertisseur", ["optimizer"] = "Optimiseur", ["settings"] = "Paramètres",
    };

    public void Refresh()
    {
        var st = App.Stats;
        var h = DateTime.Now.Hour;
        Greeting = h < 5 || h >= 18 ? "Bonsoir" : "Bonjour";
        SubGreeting = $"{DateTime.Now.ToString("dddd d MMMM yyyy", Fr)}  •  ToolHub ouvert depuis {Format.Duration(st.SessionUptime)}  •  " +
                      $"{Format.Duration(st.TotalUptime)} d'utilisation depuis le {st.Data.FirstLaunch:dd/MM/yyyy}";

        string N(string k) => Format.Number(st.Get(k));
        string Today(string k) { var v = st.GetForDay(DateTime.Today, k); return v > 0 ? $"+{Format.Number(v)} aujourd'hui" : ""; }

        Tiles =
        [
            new(SymbolRegular.CursorClick24, "Automatisation", "Clics automatiques", N(StatKeys.Clicks), Today(StatKeys.Clicks)),
            new(SymbolRegular.Screenshot24, "Écran", "Captures d'écran", N(StatKeys.Screenshots), Today(StatKeys.Screenshots)),
            new(SymbolRegular.Video24, "Écran", "Vidéos enregistrées", N(StatKeys.Videos), Today(StatKeys.Videos)),
            new(SymbolRegular.ScanText24, "Écran", "Textes copiés (OCR)", N(StatKeys.Ocr), Today(StatKeys.Ocr)),
            new(SymbolRegular.Broom24, "Fichiers", "Espace libéré", Format.Bytes(st.Get(StatKeys.CleanerBytes)), $"{N(StatKeys.CleanerRuns)} nettoyage(s)"),
            new(SymbolRegular.ArrowDownload24, "Fichiers", "Fichiers rangés", N(StatKeys.FilesSorted), Today(StatKeys.FilesSorted)),
            new(SymbolRegular.DocumentCopy24, "Fichiers", "Doublons supprimés", N(StatKeys.DuplicatesRemoved), Format.Bytes(st.Get(StatKeys.DuplicatesBytes)) + " récupérés"),
            new(SymbolRegular.Sparkle24, "Images, PDF & vidéo", "Images optimisées", N(StatKeys.ImagesOptimized), Format.Bytes(st.Get(StatKeys.OptimizerBytesSaved)) + " économisés"),
            new(SymbolRegular.Eyedropper24, "Écran", "Couleurs prélevées", N(StatKeys.Colors), Today(StatKeys.Colors)),
            new(SymbolRegular.ArrowSync24, "Images, PDF & vidéo", "Fichiers convertis", N(StatKeys.Conversions), Today(StatKeys.Conversions)),
            new(SymbolRegular.VideoClip24, "Images, PDF & vidéo", "Vidéos retouchées", N(StatKeys.VideoEdits), Today(StatKeys.VideoEdits)),
            new(SymbolRegular.Rename24, "Fichiers", "Fichiers renommés", N(StatKeys.FilesRenamed), Today(StatKeys.FilesRenamed)),
            new(SymbolRegular.Keyboard24, "Automatisation", "Macros exécutées", N(StatKeys.MacrosRun), Today(StatKeys.MacrosRun)),
            new(SymbolRegular.Note24, "Écran", "Notes créées", N(StatKeys.NotesCreated), Today(StatKeys.NotesCreated)),
            new(SymbolRegular.DataTreemap24, "Fichiers", "Analyses de disque", N(StatKeys.DiskScans), Today(StatKeys.DiskScans)),
            new(SymbolRegular.Flash24, "Accueil", "Raccourcis utilisés", N(StatKeys.HotkeysUsed), Today(StatKeys.HotkeysUsed)),
        ];

        var days = Enumerable.Range(0, 30).Select(i => DateTime.Today.AddDays(i - 29)).ToList();
        Activity = days.Select(d =>
        {
            long v = st.ActionsForDay(d);
            var detail = StatKeys.Actions.Select(k => (k, n: st.GetForDay(d, k))).Where(x => x.n > 0)
                .Select(x => $"{Label(x.k)} : {Format.Number(x.n)}");
            var tip = d.ToString("dddd d MMMM", Fr) + $"\n{Format.Number(v)} action(s)" + (v > 0 ? "\n" + string.Join("\n", detail) : "");
            return new BarPoint(d, v, tip);
        }).ToList();
        ActivityTotal = $"{Format.Number(Activity.Sum(a => a.Value))} actions";

        var opens = st.Data.ToolOpens.Where(kv => kv.Key != "dashboard").OrderByDescending(kv => kv.Value).Take(6).ToList();
        long maxOpen = opens.Count > 0 ? opens[0].Value : 1;
        // Nom court si on en a un, sinon le titre de la navigation (outils ajoutés depuis).
        string ToolName(string key) => ToolNames.TryGetValue(key, out var n) ? n : App.NavEntries.FirstOrDefault(e => e.Key == key)?.Title ?? key;
        TopTools = opens.Select(kv => new MeterRow(ToolName(kv.Key), "", (double)kv.Value / maxOpen, kv.Value)).ToList();

        Drives = DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType == DriveType.Fixed).Select(d =>
        {
            long used = d.TotalSize - d.TotalFreeSpace;
            var name = string.IsNullOrWhiteSpace(d.VolumeLabel) ? d.Name.TrimEnd('\\') : $"{d.VolumeLabel} ({d.Name.TrimEnd('\\')})";
            return new MeterRow(name, $"{Format.Bytes(d.TotalFreeSpace)} libres sur {Format.Bytes(d.TotalSize)}", (double)used / Math.Max(1, d.TotalSize));
        }).ToList();

        int failed = App.Hotkeys.FailedNames.Count();
        var games = App.Guard.RunningProtectedGames();
        States =
        [
            new(SymbolRegular.CursorClick24, "Auto-clicker", App.AutoClicker.IsRunning ? "En marche" : "Arrêté"),
            new(SymbolRegular.ArrowDownload24, "Tri des téléchargements", App.Downloads.IsWatching ? "Actif" : "Désactivé"),
            new(SymbolRegular.Keyboard24, "Raccourcis globaux", failed == 0 ? "Tous actifs" : $"{failed} en conflit"),
            new(SymbolRegular.ShieldTask24, "Protection des jeux", !App.Settings.GameGuard.Enabled ? "Désactivée" : games.Count > 0 ? "Jeu détecté : " + games[0] : "Active"),
            new(SymbolRegular.Note24, "Notes", $"{App.Notes.Notes.Count} ({App.Notes.Notes.Count(n => n.IsOpen)} affichées)"),
            new(SymbolRegular.Broom24, "Dernier nettoyage", App.Settings.Cleaner.LastClean is { } lc ? lc.ToString("dd/MM/yyyy") : "Jamais"),
            new(SymbolRegular.Power24, "Minuteur d'arrêt", App.PowerTimer.Summary is { } planned ? char.ToUpper(planned[0]) + planned[1..] : "Rien de programmé"),
        ];
    }

    private static string Label(string key) => key switch
    {
        StatKeys.AutoClickerRuns => "Sessions d'auto-clic", StatKeys.Screenshots => "Captures", StatKeys.Videos => "Vidéos", StatKeys.Ocr => "OCR",
        StatKeys.Colors => "Couleurs", StatKeys.CleanerRuns => "Nettoyages", StatKeys.FilesSorted => "Fichiers rangés", StatKeys.DuplicatesRemoved => "Doublons supprimés",
        StatKeys.ImagesOptimized => "Images optimisées", StatKeys.Conversions => "Conversions", StatKeys.MacrosRun => "Macros", StatKeys.NotesCreated => "Notes créées",
        StatKeys.DiskScans => "Analyses de disque", StatKeys.VideoEdits => "Vidéos retouchées", StatKeys.FilesRenamed => "Fichiers renommés",
        StatKeys.PaletteCommands => "Commandes de la palette", StatKeys.ClipboardPastes => "Collages depuis l'historique", StatKeys.PdfEdits => "PDF modifiés", StatKeys.AppsUpdated => "Logiciels mis à jour", _ => key,
    };
}

public partial class DashboardPage : UserControl, INavigationAware
{
    private readonly DashboardViewModel _vm = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(30) };

    public DashboardPage()
    {
        InitializeComponent();
        DataContext = _vm;
        _timer.Tick += (_, _) => { if (IsVisible) _vm.Refresh(); };
        Loaded += (_, _) => _timer.Start();
        Unloaded += (_, _) => _timer.Stop();
        App.Stats.Changed += (_, _) => { if (IsVisible) _vm.Refresh(); };
        _vm.Refresh();
    }

    public void OnNavigatedTo() => _vm.Refresh();

    private static async void Hidden(Action a)
    {
        App.Shell.WindowState = WindowState.Minimized;
        await Task.Delay(350);
        a();
    }

    private void OnQuickCapture(object sender, RoutedEventArgs e) => Hidden(App.Capture.CaptureRegion);
    private void OnQuickOcr(object sender, RoutedEventArgs e) => Hidden(() => _ = App.Ocr.CaptureAndRecognizeAsync());
    private void OnQuickColor(object sender, RoutedEventArgs e) => Hidden(App.ColorPicker.Pick);
    private void OnQuickNote(object sender, RoutedEventArgs e) => App.Notes.CreateNote(atCursor: false);
    private void OnQuickClean(object sender, RoutedEventArgs e) => App.Shell.Navigate("cleaner");
}
