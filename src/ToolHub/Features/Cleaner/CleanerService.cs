using System.IO;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Windows.Threading;
using ToolHub.Core;
using Wpf.Ui.Controls;

namespace ToolHub.Features.Cleaner;

public sealed record CleanResult(long Bytes, int Files, int Failed);

/// <summary>Emplacement à vider : dossier, filtre, âge minimal des fichiers.</summary>
public sealed record CleanTarget(string Path, string Pattern = "*", int MinAgeDays = 0, bool DeleteFolder = false);

public sealed class CleanCategory
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Description { get; init; }
    public SymbolRegular Icon { get; init; } = SymbolRegular.Delete24;
    public string? Warning { get; init; }
    /// <summary>Opération longue (plusieurs minutes) : exclue du nettoyage automatique.</summary>
    public bool IsLong { get; init; }
    public Func<IEnumerable<CleanTarget>> Targets { get; init; } = () => [];
    public Func<CancellationToken, Task<long>>? CustomAnalyze { get; init; }
    public Func<CancellationToken, Task<CleanResult>>? CustomClean { get; init; }
    public string[] ServicesToStop { get; init; } = [];
}

public sealed class CleanerService
{
    private readonly CleanerSettings _settings;
    private DispatcherTimer? _autoTimer;

    public IReadOnlyList<CleanCategory> Categories { get; }
    public bool IsBusy { get; private set; }
    public event Action<string>? Progress;
    public event EventHandler? BusyChanged;

    public CleanerService(CleanerSettings settings)
    {
        _settings = settings;
        Categories = BuildCategories();
    }

    private static string Env(Environment.SpecialFolder f) => Environment.GetFolderPath(f);
    private static string Win => Env(Environment.SpecialFolder.Windows);
    private static string Local => Env(Environment.SpecialFolder.LocalApplicationData);
    private static string Roaming => Env(Environment.SpecialFolder.ApplicationData);
    private static string ProgramData => Env(Environment.SpecialFolder.CommonApplicationData);
    private static string SysDrive => Path.GetPathRoot(Win)!;

    private static List<CleanCategory> BuildCategories() =>
    [
        new()
        {
            Id = "temp_user", Name = "Fichiers temporaires de l'utilisateur", Icon = SymbolRegular.Document24,
            Description = "Dossier %TEMP% : restes d'installations et fichiers temporaires des applications (plus d'un jour).",
            Targets = () => [new(Path.GetTempPath(), MinAgeDays: 1)],
        },
        new()
        {
            Id = "temp_windows", Name = "Fichiers temporaires de Windows", Icon = SymbolRegular.Document24,
            Description = "Dossier Windows\\Temp (plus d'un jour).",
            Targets = () => [new(Path.Combine(Win, "Temp"), MinAgeDays: 1)],
        },
        new()
        {
            Id = "wu_cache", Name = "Téléchargements de Windows Update", Icon = SymbolRegular.ArrowDownload24,
            Description = "Mises à jour déjà installées qui restent dans SoftwareDistribution\\Download. Windows les retélécharge si besoin.",
            Targets = () => [new(Path.Combine(Win, "SoftwareDistribution", "Download"))],
            ServicesToStop = ["wuauserv", "bits"],
        },
        new()
        {
            Id = "delivery_opt", Name = "Optimisation de la distribution", Icon = SymbolRegular.ArrowSync24,
            Description = "Cache de partage des mises à jour entre PC (Delivery Optimization).",
            Targets = () => [new(Path.Combine(Win, @"ServiceProfiles\NetworkService\AppData\Local\Microsoft\Windows\DeliveryOptimization\Cache")),
                             new(Path.Combine(Win, @"SoftwareDistribution\DeliveryOptimization"))],
            ServicesToStop = ["dosvc"],
        },
        new()
        {
            Id = "component_store", Name = "Anciens composants des mises à jour (WinSxS)", Icon = SymbolRegular.Storage24, IsLong = true,
            Description = "Supprime les anciennes versions des composants remplacés par les mises à jour (DISM StartComponentCleanup). Peut prendre plusieurs minutes. Le gain est mesuré à la fin.",
            CustomAnalyze = _ => Task.FromResult(-1L),
            CustomClean = ComponentCleanupAsync,
        },
        new()
        {
            Id = "recycle_bin", Name = "Corbeille", Icon = SymbolRegular.Delete24,
            Description = "Vide la corbeille de tous les disques.",
            CustomAnalyze = _ => Task.FromResult(RecycleBinSize()),
            CustomClean = _ => Task.Run(() =>
            {
                long size = RecycleBinSize();
                int hr = Native.SHEmptyRecycleBin(IntPtr.Zero, null, Native.SHERB_NOCONFIRMATION | Native.SHERB_NOPROGRESSUI | Native.SHERB_NOSOUND);
                return new CleanResult(hr == 0 ? size : 0, 0, hr == 0 ? 0 : 1);
            }),
        },
        new()
        {
            Id = "thumbnails", Name = "Cache des miniatures", Icon = SymbolRegular.ImageMultiple24,
            Description = "Aperçus des images et vidéos de l'Explorateur, recréés à la demande.",
            Targets = () => [new(Path.Combine(Local, @"Microsoft\Windows\Explorer"), "thumbcache_*.db"),
                             new(Path.Combine(Local, @"Microsoft\Windows\Explorer"), "iconcache_*.db")],
        },
        new()
        {
            Id = "crash_dumps", Name = "Rapports d'erreurs et vidages mémoire", Icon = SymbolRegular.ErrorCircle24,
            Description = "Fichiers créés lors des plantages d'applications ou de Windows (WER, minidumps, MEMORY.DMP).",
            Targets = () =>
            [
                new(Path.Combine(Local, "CrashDumps")),
                new(Path.Combine(Win, "Minidump")),
                new(Win, "MEMORY.DMP"),
                new(Path.Combine(Win, "LiveKernelReports"), "*.dmp"),
                new(Path.Combine(Local, @"Microsoft\Windows\WER\ReportArchive")),
                new(Path.Combine(Local, @"Microsoft\Windows\WER\ReportQueue")),
                new(Path.Combine(ProgramData, @"Microsoft\Windows\WER\ReportArchive")),
                new(Path.Combine(ProgramData, @"Microsoft\Windows\WER\ReportQueue")),
                new(Path.Combine(ProgramData, @"Microsoft\Windows\WER\Temp")),
            ],
        },
        new()
        {
            Id = "win_logs", Name = "Journaux de Windows", Icon = SymbolRegular.DocumentText24,
            Description = "Journaux d'installation et de mise à jour (CBS, DISM, Windows Update) de plus de 7 jours.",
            Targets = () =>
            [
                new(Path.Combine(Win, @"Logs\CBS"), MinAgeDays: 7),
                new(Path.Combine(Win, @"Logs\DISM"), MinAgeDays: 7),
                new(Path.Combine(Win, @"Logs\WindowsUpdate"), MinAgeDays: 7),
                new(Path.Combine(Win, @"Logs\MoSetup"), MinAgeDays: 7),
                new(Path.Combine(Win, @"Panther"), "*.log", MinAgeDays: 7),
                new(Path.Combine(Win, @"Logs\waasmedic"), MinAgeDays: 7),
            ],
        },
        new()
        {
            Id = "windows_old", Name = "Ancienne installation de Windows (Windows.old)", Icon = SymbolRegular.History24,
            Description = "Copie de la version précédente de Windows conservée après une mise à niveau.",
            Warning = "Après suppression, il n'est plus possible de revenir à la version précédente de Windows.",
            Targets = () =>
            [
                new(Path.Combine(SysDrive, "Windows.old"), DeleteFolder: true),
                new(Path.Combine(SysDrive, "$Windows.~BT"), DeleteFolder: true),
                new(Path.Combine(SysDrive, "$Windows.~WS"), DeleteFolder: true),
                new(Path.Combine(SysDrive, "$WinREAgent"), DeleteFolder: true),
            ],
        },
        new()
        {
            Id = "drivers_setup", Name = "Fichiers d'installation des pilotes", Icon = SymbolRegular.Games24,
            Description = "Installeurs décompressés des pilotes NVIDIA et AMD (C:\\NVIDIA, C:\\AMD), inutiles une fois le pilote installé.",
            Targets = () => [new(Path.Combine(SysDrive, "NVIDIA"), DeleteFolder: true), new(Path.Combine(SysDrive, "AMD"), DeleteFolder: true)],
        },
        new()
        {
            Id = "browser_cache", Name = "Cache des navigateurs", Icon = SymbolRegular.Earth24,
            Description = "Chrome, Edge, Brave, Opera, Vivaldi et Firefox. Les mots de passe, l'historique et les sessions ne sont pas touchés. Les navigateurs ouverts gardent une partie de leur cache.",
            Targets = BrowserTargets,
        },
        new()
        {
            Id = "shader_cache", Name = "Caches de shaders (DirectX, NVIDIA, AMD, Intel)", Icon = SymbolRegular.Games24,
            Description = "Shaders précompilés des jeux, reconstruits automatiquement.",
            Warning = "Les premiers lancements de vos jeux peuvent saccader le temps que les shaders soient recompilés.",
            Targets = () =>
            [
                new(Path.Combine(Local, "D3DSCache")), new(Path.Combine(Local, @"NVIDIA\DXCache")), new(Path.Combine(Local, @"NVIDIA\GLCache")),
                new(Path.Combine(Local, @"AMD\DxCache")), new(Path.Combine(Local, @"AMD\DxcCache")), new(Path.Combine(Local, @"AMD\VkCache")),
                new(Path.Combine(Local, @"AMD\GLCache")), new(Path.Combine(Local, @"Intel\ShaderCache")),
            ],
        },
        new()
        {
            Id = "app_caches", Name = "Caches d'applications", Icon = SymbolRegular.Apps24,
            Description = "Discord, Spotify, Steam (pages web), Slack, Teams et VS Code. Vos données et connexions sont conservées.",
            Targets = () =>
            [
                new(Path.Combine(Roaming, @"discord\Cache")), new(Path.Combine(Roaming, @"discord\Code Cache")), new(Path.Combine(Roaming, @"discord\GPUCache")),
                new(Path.Combine(Local, @"Spotify\Data")), new(Path.Combine(Local, @"Steam\htmlcache")),
                new(Path.Combine(Roaming, @"Slack\Cache")), new(Path.Combine(Roaming, @"Slack\Code Cache")),
                new(Path.Combine(Roaming, @"Code\Cache")), new(Path.Combine(Roaming, @"Code\CachedData")), new(Path.Combine(Roaming, @"Code\Code Cache")),
                new(Path.Combine(Local, @"Packages\MSTeams_8wekyb3d8bbwe\LocalCache\Microsoft\MSTeams\EBWebView\Default\Cache")),
            ],
        },
    ];

    private static IEnumerable<CleanTarget> BrowserTargets()
    {
        string[] chromium =
        [
            @"Google\Chrome\User Data", @"Microsoft\Edge\User Data", @"BraveSoftware\Brave-Browser\User Data",
            @"Vivaldi\User Data", @"Chromium\User Data",
        ];
        foreach (var root in chromium.Select(r => Path.Combine(Local, r)).Where(Directory.Exists))
        {
            foreach (var profile in SafeDirs(root).Where(d => Path.GetFileName(d) is "Default" or "Guest Profile" || Path.GetFileName(d).StartsWith("Profile ")))
            {
                yield return new(Path.Combine(profile, "Cache"));
                yield return new(Path.Combine(profile, "Code Cache"));
                yield return new(Path.Combine(profile, "GPUCache"));
            }
            yield return new(Path.Combine(root, "ShaderCache"));
            yield return new(Path.Combine(root, "GrShaderCache"));
        }
        foreach (var opera in new[] { @"Opera Software\Opera Stable", @"Opera Software\Opera GX Stable" })
        {
            yield return new(Path.Combine(Local, opera, "Cache"));
            yield return new(Path.Combine(Roaming, opera, "Code Cache"));
            yield return new(Path.Combine(Roaming, opera, "GPUCache"));
        }
        var ff = Path.Combine(Local, @"Mozilla\Firefox\Profiles");
        foreach (var p in SafeDirs(ff)) yield return new(Path.Combine(p, "cache2"));
    }

    private static IEnumerable<string> SafeDirs(string path)
    {
        try { return Directory.Exists(path) ? Directory.GetDirectories(path) : []; }
        catch { return []; }
    }

    private static readonly EnumerationOptions RecurseOpts = new()
    {
        RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint, ReturnSpecialDirectories = false,
    };

    private static IEnumerable<FileInfo> Files(CleanTarget t)
    {
        if (!Directory.Exists(t.Path)) yield break;
        var cutoff = DateTime.Now.AddDays(-t.MinAgeDays);
        var opts = t.Pattern == "*" || t.DeleteFolder ? RecurseOpts : new EnumerationOptions { RecurseSubdirectories = false, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        IEnumerable<FileInfo> files;
        try { files = new DirectoryInfo(t.Path).EnumerateFiles(t.Pattern, opts); }
        catch { yield break; }
        foreach (var f in files)
        {
            bool ok;
            try { ok = t.MinAgeDays == 0 || f.LastWriteTime < cutoff; } catch { ok = false; }
            if (ok) yield return f;
        }
    }

    public async Task<long> AnalyzeAsync(CleanCategory c, CancellationToken ct = default)
    {
        if (c.CustomAnalyze is not null) return await c.CustomAnalyze(ct);
        return await Task.Run(() =>
        {
            long total = 0;
            foreach (var t in c.Targets())
                foreach (var f in Files(t))
                {
                    ct.ThrowIfCancellationRequested();
                    try { total += f.Length; } catch { }
                }
            return total;
        }, ct);
    }

    public async Task<CleanResult> CleanAsync(CleanCategory c, CancellationToken ct = default)
    {
        if (c.CustomClean is not null) return await c.CustomClean(ct);
        return await Task.Run(() =>
        {
            var stopped = StopServices(c.ServicesToStop);
            try
            {
                long bytes = 0; int files = 0, failed = 0;
                foreach (var t in c.Targets())
                {
                    if (!Directory.Exists(t.Path)) continue;
                    if (t.DeleteFolder) TakeOwnership(t.Path);
                    foreach (var f in Files(t).ToList())
                    {
                        ct.ThrowIfCancellationRequested();
                        try
                        {
                            long len = f.Length;
                            if (f.IsReadOnly) f.IsReadOnly = false;
                            f.Delete();
                            bytes += len; files++;
                        }
                        catch { failed++; }
                    }
                    RemoveEmptyDirs(t.Path, removeRoot: t.DeleteFolder);
                }
                return new CleanResult(bytes, files, failed);
            }
            finally { StartServices(stopped); }
        }, ct);
    }

    /// <summary>Nettoie les catégories cochées. Utilisé par le bouton principal, la zone de notification et le nettoyage automatique.</summary>
    public async Task<CleanResult?> CleanSelectedAsync(bool notify, bool includeLong = true, Action<CleanCategory, CleanResult>? onCategory = null)
    {
        if (IsBusy) return null;
        SetBusy(true);
        long bytes = 0; int files = 0, failed = 0;
        try
        {
            foreach (var c in Categories.Where(c => _settings.SelectedCategories.Contains(c.Id) && (includeLong || !c.IsLong)))
            {
                Progress?.Invoke(c.Name);
                try
                {
                    var r = await CleanAsync(c);
                    bytes += r.Bytes; files += r.Files; failed += r.Failed;
                    onCategory?.Invoke(c, r);
                }
                catch (Exception ex) { Log.Error("Nettoyage " + c.Id, ex); failed++; }
            }
            _settings.LastClean = DateTime.Now;
            App.Stats.Add(StatKeys.CleanerBytes, bytes);
            App.Stats.Add(StatKeys.CleanerRuns);
            if (notify) App.Tray.Notify("Nettoyage terminé", $"{Format.Bytes(bytes)} libérés ({Format.Number(files)} fichiers supprimés).");
            return new CleanResult(bytes, files, failed);
        }
        finally { Progress?.Invoke(""); SetBusy(false); }
    }

    private void SetBusy(bool b) { IsBusy = b; BusyChanged?.Invoke(this, EventArgs.Empty); }

    public void StartAutoCleanTimer()
    {
        _autoTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(30) };
        _autoTimer.Tick += async (_, _) => await AutoCleanIfDueAsync();
        _autoTimer.Start();
        _ = Task.Delay(TimeSpan.FromMinutes(2)).ContinueWith(_ => System.Windows.Application.Current.Dispatcher.BeginInvoke(async () => await AutoCleanIfDueAsync()));
    }

    private async Task AutoCleanIfDueAsync()
    {
        int days = _settings.AutoCleanDays;
        if (days <= 0 || IsBusy) return;
        if (_settings.LastClean is { } last && DateTime.Now - last < TimeSpan.FromDays(days)) return;
        Log.Info("Nettoyage automatique");
        await CleanSelectedAsync(notify: true, includeLong: false);
    }

    // ---------- Aides système ----------
    private static long RecycleBinSize()
    {
        var info = new Native.SHQUERYRBINFO { cbSize = Marshal.SizeOf<Native.SHQUERYRBINFO>() };
        return Native.SHQueryRecycleBin(null, ref info) == 0 ? info.i64Size : 0;
    }

    private static async Task<CleanResult> ComponentCleanupAsync(CancellationToken ct)
    {
        var drive = new DriveInfo(SysDrive);
        long before = drive.AvailableFreeSpace;
        var (code, output) = await Task.Run(() => StartupManager.Run("dism.exe", "/Online /Cleanup-Image /StartComponentCleanup /NoRestart", 60 * 60 * 1000), ct);
        if (code != 0) Log.Warn("DISM : " + output);
        drive = new DriveInfo(SysDrive);
        long freed = Math.Max(0, drive.AvailableFreeSpace - before);
        return new CleanResult(freed, 0, code == 0 ? 0 : 1);
    }

    private static List<ServiceController> StopServices(string[] names)
    {
        var stopped = new List<ServiceController>();
        foreach (var n in names)
        {
            try
            {
                var sc = new ServiceController(n);
                if (sc.Status == ServiceControllerStatus.Running)
                {
                    sc.Stop();
                    sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(20));
                    stopped.Add(sc);
                }
            }
            catch (Exception ex) { Log.Warn($"Arrêt du service {n} : {ex.Message}"); }
        }
        return stopped;
    }

    private static void StartServices(List<ServiceController> services)
    {
        foreach (var sc in services)
        {
            try { sc.Start(); } catch (Exception ex) { Log.Warn($"Redémarrage du service {sc.ServiceName} : {ex.Message}"); }
            finally { sc.Dispose(); }
        }
    }

    /// <summary>Windows.old appartient à TrustedInstaller : on en prend possession avant de le supprimer.</summary>
    private static void TakeOwnership(string path)
    {
        StartupManager.Run("takeown.exe", $"/F \"{path}\" /R /A /D O", 30 * 60 * 1000);
        StartupManager.Run("takeown.exe", $"/F \"{path}\" /R /A /D Y", 30 * 60 * 1000);
        StartupManager.Run("icacls.exe", $"\"{path}\" /grant *S-1-5-32-544:F /T /C /Q", 30 * 60 * 1000);
    }

    private static void RemoveEmptyDirs(string root, bool removeRoot)
    {
        try
        {
            foreach (var d in Directory.EnumerateDirectories(root, "*", RecurseOpts).OrderByDescending(d => d.Length))
            {
                try
                {
                    var di = new DirectoryInfo(d);
                    if (di.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                    if (!di.EnumerateFileSystemInfos().Any()) { di.Attributes = FileAttributes.Directory; di.Delete(); }
                }
                catch { }
            }
            if (removeRoot && !Directory.EnumerateFileSystemEntries(root).Any()) Directory.Delete(root);
        }
        catch { }
    }
}
