using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;

namespace ToolHub.Core;

public enum ThemeMode { Systeme, Sombre, Clair }
public enum BackdropKind { Mica, MicaTeinte, Acrylique }
public enum MouseButtonKind { Gauche, Droit, Milieu }
public enum ClickKind { Simple, Double }
public enum RepeatMode { JusquaArret, NombreDeClics, Duree }
public enum PositionMode { Curseur, Fixe }
public enum TriggerMode { Bascule, Maintenir }
public enum DateSortMode { Aucun, ParJour, ParMois, ParAnnee }
public enum ImageFileFormat { Png, Jpg }
public enum VideoFormat { Mp4, Gif, WebM, Mkv }
public enum AudioCapture { SansSon, SonDuPc, Micro, SonDuPcEtMicro }
public enum NotificationClick { Annoter, AfficherDansLeDossier, OuvrirLImage, Epingler }
public enum ReminderRepeat { Jamais, ChaqueJour, JoursOuvres, ChaqueSemaine, ChaqueMois }
public enum FullscreenTarget { EcranActif, TousLesEcrans }
public enum ColorFormat { Hex, Rgb, Hsl }
public enum VideoAction { Couper, Compresser, ExtraireLeSon, Gif }
public enum AudioOutput { Mp3, M4a, Wav }
public enum NameCase { Inchangee, Minuscules, Majuscules, Titre }
public enum RenameSort { OrdreAjout, Nom, DatePriseDeVue, DateModification, Taille }
public enum PdfImageQuality { Inchangees, Standard150, Ecran96 }
public enum PdfSplitMode { UneParPage, ParGroupes, Plages }
public enum PowerAction { Arreter, Redemarrer, Veille, VeilleProlongee }

public sealed partial class GeneralSettings : ObservableObject
{
    [ObservableProperty] private bool _startWithWindows;
    [ObservableProperty] private bool _startMinimized;
    [ObservableProperty] private bool _closeToTray = true;
    [ObservableProperty] private ThemeMode _theme = ThemeMode.Systeme;
    /// <summary>Couleur d'accentuation « #RRGGBB » ; vide : celle de Windows.</summary>
    [ObservableProperty] private string _accentColor = "";
    /// <summary>Icônes de la navigation et du tableau de bord colorées par catégorie.</summary>
    [ObservableProperty] private bool _colorfulIcons = true;
    [ObservableProperty] private BackdropKind _backdrop = BackdropKind.Mica;
    /// <summary>Menu latéral réduit aux icônes.</summary>
    [ObservableProperty] private bool _compactNav;
    /// <summary>Outils épinglés en haut du menu, dans l'ordre choisi (clés de navigation).</summary>
    public ObservableCollection<string> FavoriteTools { get; set; } = [];
    /// <summary>Outils retirés du menu (toujours accessibles par la palette de commandes).</summary>
    public ObservableCollection<string> HiddenTools { get; set; } = [];
    [ObservableProperty] private bool _showNotifications = true;
    [ObservableProperty] private Hotkey _openHubHotkey = new();
    [ObservableProperty] private Hotkey _paletteHotkey = new(ModifierKeys.Control | ModifierKeys.Alt, Key.T);
    /// <summary>Ctrl+Alt+T est passé de « Ouvrir ToolHub » à la palette (qui propose « Ouvrir ToolHub » en premier).</summary>
    [ObservableProperty] private bool _paletteMigrated;
    [ObservableProperty] private bool _explorerMenu = true;
    /// <summary>Nombre d'utilisations de chaque commande de la palette (les plus utilisées remontent).</summary>
    public Dictionary<string, int> PaletteUsage { get; set; } = new();
}

public sealed partial class ClipboardSettings : ObservableObject
{
    [ObservableProperty] private bool _enabled = true;
    [ObservableProperty] private int _maxItems = 100;
    [ObservableProperty] private bool _keepImages = true;
    [ObservableProperty] private bool _keepAfterRestart = true;
    [ObservableProperty] private Hotkey _hotkey = new(ModifierKeys.Control | ModifierKeys.Alt, Key.V);
    [ObservableProperty] private Hotkey _plainPasteHotkey = new(ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Shift, Key.V);
}

public sealed partial class PdfToolsSettings : ObservableObject
{
    [ObservableProperty] private PdfImageQuality _imageQuality = PdfImageQuality.Inchangees;
    [ObservableProperty] private PdfSplitMode _splitMode = PdfSplitMode.UneParPage;
    [ObservableProperty] private int _splitGroup = 2;
    [ObservableProperty] private string _splitRanges = "1-3, 4-";
}

public sealed partial class UpdatesSettings : ObservableObject
{
    [ObservableProperty] private bool _autoCheck = true;
    [ObservableProperty] private bool _includeUnknown;
    [ObservableProperty] private DateTime? _lastCheck;
    /// <summary>Identifiants winget à ne plus proposer.</summary>
    public ObservableCollection<string> Ignored { get; set; } = [];
}

public sealed partial class PowerTimerSettings : ObservableObject
{
    [ObservableProperty] private PowerAction _action = PowerAction.Arreter;
    /// <summary>À une heure précise plutôt que dans un nombre de minutes.</summary>
    [ObservableProperty] private bool _atTime;
    [ObservableProperty] private int _minutes = 60;
    /// <summary>Heure choisie, « HH:mm ».</summary>
    [ObservableProperty] private string _time = "23:00";
    /// <summary>Ferme les applications sans attendre (arrêt et redémarrage) : le travail non enregistré est perdu.</summary>
    [ObservableProperty] private bool _forceClose;
    /// <summary>Programmation en cours, gardée pour la reprendre après une relance de ToolHub (mise à jour).</summary>
    [ObservableProperty] private DateTime? _scheduledAt;
    [ObservableProperty] private PowerAction _scheduledAction;
    [ObservableProperty] private bool _scheduledForce;
}

public sealed partial class AutoClickerSettings : ObservableObject
{
    [ObservableProperty] private int _hours;
    [ObservableProperty] private int _minutes;
    [ObservableProperty] private int _seconds;
    [ObservableProperty] private int _milliseconds = 100;
    [ObservableProperty] private int _randomMs;
    [ObservableProperty] private MouseButtonKind _button = MouseButtonKind.Gauche;
    [ObservableProperty] private ClickKind _clickKind = ClickKind.Simple;
    [ObservableProperty] private RepeatMode _repeatMode = RepeatMode.JusquaArret;
    [ObservableProperty] private int _repeatCount = 100;
    [ObservableProperty] private int _durationSeconds = 60;
    [ObservableProperty] private PositionMode _positionMode = PositionMode.Curseur;
    [ObservableProperty] private int _fixedX;
    [ObservableProperty] private int _fixedY;
    [ObservableProperty] private TriggerMode _triggerMode = TriggerMode.Bascule;
    [ObservableProperty] private Hotkey _hotkey = new(ModifierKeys.None, Key.F6);

    public int TotalIntervalMs => Math.Max(1, ((Hours * 60 + Minutes) * 60 + Seconds) * 1000 + Milliseconds);
}

public sealed partial class GameGuardSettings : ObservableObject
{
    [ObservableProperty] private bool _enabled = true;
    /// <summary>Noms de processus (sans .exe) des jeux protégés par un anti-cheat.</summary>
    public ObservableCollection<string> Processes { get; set; } = new(DefaultProcesses);

    public static readonly string[] DefaultProcesses =
    [
        // Riot (Vanguard)
        "VALORANT-Win64-Shipping", "VALORANT", "League of Legends", "LeagueClient", "LeagueClientUx", "RiotClientServices", "LoR",
        // Battle.net (Warden)
        "Overwatch", "Diablo IV", "Wow", "WowClassic", "Hearthstone", "Heroes of the Storm", "StarCraft II", "SC2_x64", "cod", "Battle.net",
        // Easy Anti-Cheat / BattlEye / VAC / autres
        "FortniteClient-Win64-Shipping", "r5apex", "r5apex_dx12", "cs2", "csgo", "dota2", "RainbowSix", "RainbowSix_BE", "TslGame",
        "EscapeFromTarkov", "DeadByDaylight-Win64-Shipping", "destiny2", "GTA5", "GTA5_Enhanced", "FiveM", "Rust", "DayZ_x64",
        "EFT", "TheFinals", "Discovery", "MarvelRivals_Launcher", "Marvel-Win64-Shipping", "FC25", "FC26", "eldenring", "nightreign",
        "PUBG", "bf2042", "bf6", "Warframe.x64", "ffxiv_dx11", "BlackDesert64", "LostArk", "NewWorld", "Naraka", "Hunt",
        "VRChat", "Paladins", "SmiteGame", "Halo Infinite", "XDefiant", "Splitgate", "Deadlock", "project8",
    ];
}

public sealed partial class CaptureSettings : ObservableObject
{
    [ObservableProperty] private string _folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Captures ToolHub");
    [ObservableProperty] private string _videoFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "Captures ToolHub");
    [ObservableProperty] private DateSortMode _sortMode = DateSortMode.ParMois;
    [ObservableProperty] private string _filePrefix = "Capture";
    [ObservableProperty] private ImageFileFormat _imageFormat = ImageFileFormat.Png;
    [ObservableProperty] private int _jpgQuality = 92;
    [ObservableProperty] private bool _copyToClipboard = true;
    [ObservableProperty] private bool _openEditorAfter;
    [ObservableProperty] private bool _showNotification = true;
    [ObservableProperty] private NotificationClick _notificationClick = NotificationClick.Annoter;
    [ObservableProperty] private FullscreenTarget _fullscreenTarget = FullscreenTarget.EcranActif;
    [ObservableProperty] private Hotkey _regionHotkey = new(ModifierKeys.None, Key.Snapshot);
    [ObservableProperty] private Hotkey _windowHotkey = new(ModifierKeys.Alt, Key.Snapshot);
    [ObservableProperty] private Hotkey _fullscreenHotkey = new(ModifierKeys.Control, Key.Snapshot);
    [ObservableProperty] private Hotkey _videoHotkey = new(ModifierKeys.Control | ModifierKeys.Shift, Key.Snapshot);
    /// <summary>Capture une zone et la garde affichée par-dessus les autres fenêtres.</summary>
    [ObservableProperty] private Hotkey _pinHotkey = new(ModifierKeys.Control | ModifierKeys.Alt, Key.P);
    [ObservableProperty] private VideoFormat _videoFormat = VideoFormat.Mp4;
    [ObservableProperty] private int _videoFps = 30;
    [ObservableProperty] private int _gifFps = 15;
    [ObservableProperty] private int _gifMaxWidth = 960;
    [ObservableProperty] private bool _recordCursor = true;
    [ObservableProperty] private AudioCapture _audioSource = AudioCapture.SonDuPc;
    [ObservableProperty] private int _videoQuality = 2; // 0 = léger, 1 = standard, 2 = haute, 3 = maximale
}

public sealed partial class OcrSettings : ObservableObject
{
    [ObservableProperty] private Hotkey _hotkey = new(ModifierKeys.Control | ModifierKeys.Alt, Key.O);
    [ObservableProperty] private string _language = "";
    [ObservableProperty] private bool _keepLineBreaks = true;
}

public sealed partial class ColorPickerSettings : ObservableObject
{
    [ObservableProperty] private Hotkey _hotkey = new(ModifierKeys.Control | ModifierKeys.Alt, Key.C);
    [ObservableProperty] private ColorFormat _copyFormat = ColorFormat.Hex;
    public ObservableCollection<string> History { get; set; } = [];
}

public sealed partial class NotesSettings : ObservableObject
{
    [ObservableProperty] private Hotkey _newNoteHotkey = new(ModifierKeys.Control | ModifierKeys.Alt, Key.N);
    [ObservableProperty] private Hotkey _toggleNotesHotkey = new(ModifierKeys.Control | ModifierKeys.Alt, Key.H);
}

public sealed partial class SortRule : ObservableObject
{
    [ObservableProperty] private bool _enabled = true;
    [ObservableProperty] private string _name = "";
    [ObservableProperty] private string _extensions = "";
    [ObservableProperty] private string _targetFolder = "";

    public bool Matches(string ext)
    {
        ext = ext.TrimStart('.').ToLowerInvariant();
        return Extensions.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries)
            .Any(e => e.TrimStart('.').Equals(ext, StringComparison.OrdinalIgnoreCase));
    }
}

public sealed partial class DownloadsSettings : ObservableObject
{
    [ObservableProperty] private bool _enabled;
    [ObservableProperty] private string _watchFolder = AppPaths.Downloads;
    [ObservableProperty] private int _delaySeconds = 3;
    public ObservableCollection<SortRule> Rules { get; set; } = DefaultRules();

    public static ObservableCollection<SortRule> DefaultRules()
    {
        string pics = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
        string vids = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
        string music = Environment.GetFolderPath(Environment.SpecialFolder.MyMusic);
        string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        string dl = AppPaths.Downloads;
        return
        [
            new() { Name = "Images", Extensions = "jpg, jpeg, png, gif, webp, bmp, svg, heic, avif, ico, tif, tiff", TargetFolder = Path.Combine(pics, "Téléchargements") },
            new() { Name = "Vidéos", Extensions = "mp4, mkv, avi, mov, webm, wmv, flv, m4v", TargetFolder = Path.Combine(vids, "Téléchargements") },
            new() { Name = "Musique", Extensions = "mp3, wav, flac, aac, ogg, m4a, opus, wma", TargetFolder = Path.Combine(music, "Téléchargements") },
            new() { Name = "Documents", Extensions = "pdf, doc, docx, xls, xlsx, ppt, pptx, odt, ods, odp, txt, rtf, csv, md, epub", TargetFolder = Path.Combine(docs, "Téléchargements") },
            new() { Name = "Archives", Extensions = "zip, rar, 7z, tar, gz, bz2, xz, iso", TargetFolder = Path.Combine(dl, "Archives") },
            new() { Name = "Installeurs", Extensions = "exe, msi, msix, msixbundle, appx", TargetFolder = Path.Combine(dl, "Installeurs") },
            new() { Name = "Torrents", Extensions = "torrent", TargetFolder = Path.Combine(dl, "Torrents") },
        ];
    }
}

public sealed partial class CleanerSettings : ObservableObject
{
    public ObservableCollection<string> SelectedCategories { get; set; } =
        ["temp_user", "temp_windows", "wu_cache", "delivery_opt", "recycle_bin", "thumbnails", "crash_dumps", "win_logs"];
    [ObservableProperty] private int _autoCleanDays;
    [ObservableProperty] private DateTime? _lastClean;
}

public sealed partial class DuplicatesSettings : ObservableObject
{
    [ObservableProperty] private int _minSizeKb = 1024;
    [ObservableProperty] private bool _skipSystemFolders = true;
    [ObservableProperty] private bool _skipAppData = true;
}

public sealed partial class OptimizerSettings : ObservableObject
{
    [ObservableProperty] private int _preset = 1; // 0 = qualité max, 1 = équilibré, 2 = taille minimale
    [ObservableProperty] private int _maxDimension;
    [ObservableProperty] private bool _convertToWebp;
    [ObservableProperty] private bool _stripMetadata = true;
    [ObservableProperty] private bool _overwrite;
}

public sealed partial class ConverterSettings : ObservableObject
{
    [ObservableProperty] private int _quality = 90;
    [ObservableProperty] private int _pdfDpi = 150;
    [ObservableProperty] private string _outputFolder = "";
    [ObservableProperty] private bool _pdfA4;
}

public sealed partial class VideoToolsSettings : ObservableObject
{
    [ObservableProperty] private VideoAction _action = VideoAction.Couper;
    [ObservableProperty] private bool _fastCut;
    [ObservableProperty] private bool _mute;
    [ObservableProperty] private int _targetMb = 10;
    [ObservableProperty] private AudioOutput _audioFormat = AudioOutput.Mp3;
    [ObservableProperty] private int _gifFps = 15;
    [ObservableProperty] private int _gifWidth = 640;
}

public sealed partial class RenameSettings : ObservableObject
{
    [ObservableProperty] private string _template = "{nom}";
    [ObservableProperty] private int _numberStart = 1;
    [ObservableProperty] private int _numberStep = 1;
    [ObservableProperty] private int _numberDigits; // 0 = automatique
    [ObservableProperty] private int _dateFormat; // index dans RenameEngine.DateFormats
    [ObservableProperty] private string _search = "";
    [ObservableProperty] private string _replace = "";
    [ObservableProperty] private bool _useRegex;
    [ObservableProperty] private bool _matchCase;
    [ObservableProperty] private NameCase _case = NameCase.Inchangee;
    [ObservableProperty] private bool _lowerExtension = true;
    [ObservableProperty] private RenameSort _sort = RenameSort.Nom;
}

public sealed class AppSettings
{
    public GeneralSettings General { get; set; } = new();
    public AutoClickerSettings AutoClicker { get; set; } = new();
    public GameGuardSettings GameGuard { get; set; } = new();
    public CaptureSettings Capture { get; set; } = new();
    public OcrSettings Ocr { get; set; } = new();
    public ColorPickerSettings ColorPicker { get; set; } = new();
    public NotesSettings Notes { get; set; } = new();
    public DownloadsSettings Downloads { get; set; } = new();
    public CleanerSettings Cleaner { get; set; } = new();
    public DuplicatesSettings Duplicates { get; set; } = new();
    public OptimizerSettings Optimizer { get; set; } = new();
    public ConverterSettings Converter { get; set; } = new();
    public VideoToolsSettings VideoTools { get; set; } = new();
    public RenameSettings Rename { get; set; } = new();
    public ClipboardSettings Clipboard { get; set; } = new();
    public PdfToolsSettings PdfTools { get; set; } = new();
    public UpdatesSettings Updates { get; set; } = new();
    public PowerTimerSettings PowerTimer { get; set; } = new();

    private const string FileName = "settings.json";
    private Debouncer? _saver;

    public static AppSettings Load()
    {
        var s = JsonStore.Load<AppSettings>(FileName);
        bool migrated = false;
        if (!s.General.PaletteMigrated)
        {
            // Ctrl+Alt+T ouvrait ToolHub : il ouvre maintenant la palette (Entrée sur « Ouvrir ToolHub » fait la même chose).
            if (s.General.OpenHubHotkey.Equals(s.General.PaletteHotkey)) s.General.OpenHubHotkey = new Hotkey();
            s.General.PaletteMigrated = true;
            migrated = true;
        }
        s.Attach();
        if (migrated) s.Save();
        return s;
    }

    public void Save() => _saver?.Trigger();
    public void Flush() => _saver?.Flush();

    /// <summary>Toute modification d'un réglage déclenche une sauvegarde différée.</summary>
    private void Attach()
    {
        _saver = new Debouncer(TimeSpan.FromMilliseconds(600), () => JsonStore.Save(FileName, this));
        foreach (var section in new ObservableObject[] { General, AutoClicker, GameGuard, Capture, Ocr, ColorPicker, Notes, Downloads, Cleaner, Duplicates, Optimizer, Converter, VideoTools, Rename, Clipboard, PdfTools, Updates, PowerTimer })
            section.PropertyChanged += OnChanged;
        Updates.Ignored.CollectionChanged += OnCollectionChanged;
        General.FavoriteTools.CollectionChanged += OnCollectionChanged;
        General.HiddenTools.CollectionChanged += OnCollectionChanged;
        GameGuard.Processes.CollectionChanged += OnCollectionChanged;
        ColorPicker.History.CollectionChanged += OnCollectionChanged;
        Cleaner.SelectedCategories.CollectionChanged += OnCollectionChanged;
        Downloads.Rules.CollectionChanged += (s, e) =>
        {
            if (e.NewItems != null) foreach (SortRule r in e.NewItems) r.PropertyChanged += OnChanged;
            Save();
        };
        foreach (var r in Downloads.Rules) r.PropertyChanged += OnChanged;
    }

    private void OnChanged(object? sender, PropertyChangedEventArgs e) => Save();
    private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => Save();
}
