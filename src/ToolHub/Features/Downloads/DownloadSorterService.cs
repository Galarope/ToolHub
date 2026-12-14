using System.IO;
using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using ToolHub.Core;

namespace ToolHub.Features.Downloads;

public sealed record SortLogEntry(DateTime Time, string FileName, string Rule, string Destination)
{
    public string TimeLabel => Time.ToString("dd/MM HH:mm:ss");
}

/// <summary>Surveille le dossier Téléchargements et range chaque nouveau fichier selon son extension.</summary>
public sealed class DownloadSorterService : IDisposable
{
    private static readonly HashSet<string> PartialExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".crdownload", ".part", ".partial", ".tmp", ".download", ".opdownload", ".!ut", ".!qb", ".aria2", ".dtapart" };

    private readonly DownloadsSettings _settings;
    private FileSystemWatcher? _watcher;
    private readonly ConcurrentDictionary<string, DateTime> _pending = new(StringComparer.OrdinalIgnoreCase);
    private readonly Timer _timer;

    public ObservableCollection<SortLogEntry> LogEntries { get; } = [];
    public bool IsWatching => _watcher is not null;
    public event EventHandler? StateChanged;

    public DownloadSorterService(DownloadsSettings settings)
    {
        _settings = settings;
        _timer = new Timer(_ => ProcessPending(), null, Timeout.Infinite, Timeout.Infinite);
        _settings.PropertyChanged += OnSettingsChanged;
    }

    private void OnSettingsChanged(object? s, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(DownloadsSettings.Enabled) or nameof(DownloadsSettings.WatchFolder)) ApplySettings();
    }

    public void ApplySettings()
    {
        StopWatching();
        if (_settings.Enabled && Directory.Exists(_settings.WatchFolder))
        {
            _watcher = new FileSystemWatcher(_settings.WatchFolder)
            {
                IncludeSubdirectories = false,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.LastWrite,
                InternalBufferSize = 64 * 1024,
            };
            _watcher.Created += (_, e) => Queue(e.FullPath);
            _watcher.Renamed += (_, e) => Queue(e.FullPath);
            _watcher.Changed += (_, e) => Queue(e.FullPath);
            _watcher.Error += (_, e) => { Log.Error("Surveillance des téléchargements", e.GetException()); Application.Current.Dispatcher.BeginInvoke(ApplySettings); };
            _watcher.EnableRaisingEvents = true;
            _timer.Change(1000, 1000);
            Log.Info("Tri des téléchargements actif sur " + _settings.WatchFolder);
        }
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void StopWatching()
    {
        _timer.Change(Timeout.Infinite, Timeout.Infinite);
        _watcher?.Dispose();
        _watcher = null;
    }

    private void Queue(string path)
    {
        if (PartialExtensions.Contains(Path.GetExtension(path))) return;
        _pending[path] = DateTime.Now;
    }

    private void ProcessPending()
    {
        var delay = TimeSpan.FromSeconds(Math.Max(1, _settings.DelaySeconds));
        foreach (var (path, time) in _pending.ToArray())
        {
            if (DateTime.Now - time < delay) continue;
            _pending.TryRemove(path, out _);
            if (!File.Exists(path)) continue;
            // Firefox crée un fichier vide à côté du « .part » : on attend que le vrai fichier le remplace.
            if (PartialExtensions.Any(ext => File.Exists(path + ext))) continue;
            try { if (new FileInfo(path).Length == 0) continue; } catch { continue; }
            if (!IsReady(path)) { _pending[path] = DateTime.Now; continue; } // encore en cours d'écriture
            Sort(path);
        }
    }

    /// <summary>Le fichier est fini s'il peut être ouvert en exclusivité.</summary>
    private static bool IsReady(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
            return true;
        }
        catch { return false; }
    }

    /// <summary>Range un fichier selon la première règle qui correspond. Retourne true s'il a été déplacé.</summary>
    public bool Sort(string path)
    {
        try
        {
            var fi = new FileInfo(path);
            if (!fi.Exists || fi.Attributes.HasFlag(FileAttributes.Hidden) || fi.Name.StartsWith("~$") || fi.Name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) return false;
            if (PartialExtensions.Contains(fi.Extension)) return false;
            var rule = _settings.Rules.FirstOrDefault(r => r.Enabled && !string.IsNullOrWhiteSpace(r.TargetFolder) && r.Matches(fi.Extension));
            if (rule is null) return false;
            var target = Environment.ExpandEnvironmentVariables(rule.TargetFolder);
            if (Path.GetFullPath(target).TrimEnd('\\').Equals(Path.GetFullPath(fi.DirectoryName!).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return false;
            Directory.CreateDirectory(target);
            var dest = Format.UniquePath(Path.Combine(target, fi.Name));
            fi.MoveTo(dest);
            App.Stats.Add(StatKeys.FilesSorted);
            Application.Current.Dispatcher.BeginInvoke(() =>
            {
                LogEntries.Insert(0, new SortLogEntry(DateTime.Now, fi.Name, rule.Name, dest));
                while (LogEntries.Count > 200) LogEntries.RemoveAt(LogEntries.Count - 1);
            });
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn($"Tri de {path} : {ex.Message}");
            return false;
        }
    }

    /// <summary>Trie les fichiers déjà présents dans le dossier surveillé.</summary>
    public async Task<int> SortExistingAsync()
    {
        var folder = _settings.WatchFolder;
        return await Task.Run(() =>
        {
            if (!Directory.Exists(folder)) return 0;
            int n = 0;
            foreach (var f in Directory.GetFiles(folder))
                if (IsReady(f) && Sort(f)) n++;
            return n;
        });
    }

    public void Dispose()
    {
        StopWatching();
        _timer.Dispose();
    }
}
