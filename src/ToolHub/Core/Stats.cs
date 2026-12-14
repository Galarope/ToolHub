namespace ToolHub.Core;

/// <summary>Clés des compteurs affichés dans le tableau de bord.</summary>
public static class StatKeys
{
    public const string Clicks = "clicks";
    public const string AutoClickerRuns = "autoclicker_runs";
    public const string Screenshots = "screenshots";
    public const string Videos = "videos";
    public const string Ocr = "ocr";
    public const string Colors = "colors";
    public const string CleanerBytes = "cleaner_bytes";
    public const string CleanerRuns = "cleaner_runs";
    public const string FilesSorted = "files_sorted";
    public const string DuplicatesRemoved = "duplicates_removed";
    public const string DuplicatesBytes = "duplicates_bytes";
    public const string ImagesOptimized = "images_optimized";
    public const string OptimizerBytesSaved = "optimizer_bytes_saved";
    public const string Conversions = "conversions";
    public const string MacrosRun = "macros_run";
    public const string NotesCreated = "notes_created";
    public const string DiskScans = "disk_scans";
    public const string HotkeysUsed = "hotkeys_used";
    public const string VideoEdits = "video_edits";
    public const string FilesRenamed = "files_renamed";
    public const string PaletteCommands = "palette_commands";
    public const string ClipboardPastes = "clipboard_pastes";
    public const string PdfEdits = "pdf_edits";
    public const string AppsUpdated = "apps_updated";
    public const string Pins = "pins";
    public const string Reminders = "reminders";

    /// <summary>Compteurs qui représentent une « action » (utilisés pour le graphique d'activité).</summary>
    public static readonly string[] Actions =
        [AutoClickerRuns, Screenshots, Videos, Ocr, Colors, CleanerRuns, FilesSorted, DuplicatesRemoved, ImagesOptimized, Conversions, MacrosRun, NotesCreated, DiskScans, VideoEdits, FilesRenamed, PaletteCommands, ClipboardPastes, PdfEdits, AppsUpdated, Pins, Reminders];
}

public sealed class StatsData
{
    public DateTime FirstLaunch { get; set; } = DateTime.Now;
    public long Launches { get; set; }
    public double UptimeSeconds { get; set; }
    public Dictionary<string, long> Totals { get; set; } = new();
    /// <summary>Clé = date yyyy-MM-dd, valeur = compteurs du jour.</summary>
    public Dictionary<string, Dictionary<string, long>> Daily { get; set; } = new();
    /// <summary>Nombre d'ouvertures de chaque outil.</summary>
    public Dictionary<string, long> ToolOpens { get; set; } = new();
}

public sealed class StatsService : IDisposable
{
    private const string FileName = "stats.json";
    private readonly object _gate = new();
    private readonly Debouncer _saver;
    private DateTime _sessionStart = DateTime.Now;
    public StatsData Data { get; }

    public event EventHandler? Changed;

    public StatsService()
    {
        Data = JsonStore.Load<StatsData>(FileName);
        Data.Launches++;
        _saver = new Debouncer(TimeSpan.FromSeconds(5), SaveNow);
        _saver.Trigger();
    }

    public void Add(string key, long amount = 1)
    {
        if (amount == 0) return;
        lock (_gate)
        {
            Data.Totals[key] = Data.Totals.GetValueOrDefault(key) + amount;
            var day = DateTime.Today.ToString("yyyy-MM-dd");
            if (!Data.Daily.TryGetValue(day, out var d)) Data.Daily[day] = d = new();
            d[key] = d.GetValueOrDefault(key) + amount;
        }
        _saver.Trigger();
        System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => Changed?.Invoke(this, EventArgs.Empty));
    }

    public void ToolOpened(string tool)
    {
        lock (_gate) Data.ToolOpens[tool] = Data.ToolOpens.GetValueOrDefault(tool) + 1;
        _saver.Trigger();
    }

    public long Get(string key) { lock (_gate) return Data.Totals.GetValueOrDefault(key); }

    public long GetForDay(DateTime day, string key)
    {
        lock (_gate)
            return Data.Daily.TryGetValue(day.ToString("yyyy-MM-dd"), out var d) ? d.GetValueOrDefault(key) : 0;
    }

    public long ActionsForDay(DateTime day)
    {
        lock (_gate)
            return Data.Daily.TryGetValue(day.ToString("yyyy-MM-dd"), out var d)
                ? StatKeys.Actions.Sum(k => d.GetValueOrDefault(k)) : 0;
    }

    public TimeSpan TotalUptime => TimeSpan.FromSeconds(Data.UptimeSeconds + (DateTime.Now - _sessionStart).TotalSeconds);
    public TimeSpan SessionUptime => DateTime.Now - _sessionStart;

    public void Reset()
    {
        lock (_gate)
        {
            Data.Totals.Clear(); Data.Daily.Clear(); Data.ToolOpens.Clear();
            Data.UptimeSeconds = 0; Data.Launches = 1; Data.FirstLaunch = DateTime.Now;
            _sessionStart = DateTime.Now;
        }
        SaveNow();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void SaveNow()
    {
        lock (_gate)
        {
            var now = DateTime.Now;
            Data.UptimeSeconds += (now - _sessionStart).TotalSeconds;
            _sessionStart = now;
            // On ne garde qu'un an d'historique quotidien.
            var limit = DateTime.Today.AddDays(-366).ToString("yyyy-MM-dd");
            foreach (var k in Data.Daily.Keys.Where(k => string.CompareOrdinal(k, limit) < 0).ToList()) Data.Daily.Remove(k);
            JsonStore.Save(FileName, Data);
        }
    }

    public void Dispose() { _saver.Flush(); _saver.Dispose(); }
}
