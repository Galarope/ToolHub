using System.Diagnostics;

namespace ToolHub.Core;

/// <summary>
/// Mise à jour « à chaud » : une nouvelle version déposée dans le dossier <c>update\</c> à côté de l'exe
/// est détectée ; un clic sur « Relancer » échange les fichiers et redémarre ToolHub.
/// L'exe en cours d'exécution ne peut pas être écrasé, mais Windows autorise à le renommer :
/// on le renomme en ToolHub.old.exe (supprimé au démarrage suivant) et on met la nouvelle version à sa place.
/// </summary>
public sealed class UpdateService : IDisposable
{
    public static string ExeDir => Path.GetDirectoryName(AppPaths.ExePath)!;
    public static string UpdateDir => Path.Combine(ExeDir, "update");
    public static string StagedExe => Path.Combine(UpdateDir, Path.GetFileName(AppPaths.ExePath));
    private static string NotesFile => Path.Combine(UpdateDir, "notes.txt");
    private static string AppliedNotesFile => Path.Combine(AppPaths.LocalDir, "derniere-mise-a-jour.txt");

    private FileSystemWatcher? _watcher;
    private readonly Timer _debounce;

    /// <summary>Levé (sur le thread de l'interface) quand une nouvelle version complète est prête.</summary>
    public event Action<DateTime, string?>? Ready;
    public bool IsReady { get; private set; }

    public UpdateService() => _debounce = new Timer(_ => Check(), null, Timeout.Infinite, Timeout.Infinite);

    public void Start()
    {
        CleanupOldExes();
        try
        {
            Directory.CreateDirectory(UpdateDir);
            _watcher = new FileSystemWatcher(UpdateDir)
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
                EnableRaisingEvents = true,
            };
            _watcher.Created += (_, _) => Schedule();
            _watcher.Changed += (_, _) => Schedule();
            _watcher.Renamed += (_, _) => Schedule();
        }
        catch (Exception ex) { Log.Warn("Surveillance des mises à jour impossible : " + ex.Message); }
        Schedule();
    }

    // La compilation écrit le fichier en plusieurs fois : on attend qu'il soit stable.
    private void Schedule() => _debounce.Change(2000, Timeout.Infinite);

    private void Check()
    {
        try
        {
            var staged = new FileInfo(StagedExe);
            if (!staged.Exists || staged.Length < 1_000_000) return;
            if (staged.LastWriteTimeUtc <= File.GetLastWriteTimeUtc(AppPaths.ExePath)) return;   // pas plus récent
            try { using var _ = new FileStream(staged.FullName, FileMode.Open, FileAccess.Read, FileShare.None); }
            catch (IOException) { Schedule(); return; }                                            // encore en écriture

            string? notes = File.Exists(NotesFile) ? File.ReadAllText(NotesFile) : null;
            IsReady = true;
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => Ready?.Invoke(staged.LastWriteTime, notes));
        }
        catch (Exception ex) { Log.Warn("Vérification de mise à jour : " + ex.Message); }
    }

    /// <summary>Échange les fichiers et lance la nouvelle version. L'appelant quitte ensuite l'application.</summary>
    public static void ApplyAndLaunch(string extraArgs)
    {
        string exe = AppPaths.ExePath;
        string old = Path.Combine(ExeDir, "ToolHub.old.exe");
        try { if (File.Exists(old)) File.Delete(old); }
        catch { old = Path.Combine(ExeDir, $"ToolHub.old-{DateTime.Now:yyyyMMddHHmmss}.exe"); }

        File.Move(exe, old);
        try { File.Move(StagedExe, exe); }
        catch { File.Move(old, exe); throw; }

        try
        {
            if (File.Exists(NotesFile)) { File.Copy(NotesFile, AppliedNotesFile, true); File.Delete(NotesFile); }
            else File.WriteAllText(AppliedNotesFile, "");
        }
        catch { }

        Process.Start(new ProcessStartInfo(exe, $"--after-update {Environment.ProcessId} {extraArgs}".Trim()) { UseShellExecute = false, WorkingDirectory = ExeDir });
    }

    /// <summary>Notes de la mise à jour qui vient d'être appliquée (lues une seule fois).</summary>
    public static string? TakeAppliedNotes()
    {
        try
        {
            if (!File.Exists(AppliedNotesFile)) return null;
            var t = File.ReadAllText(AppliedNotesFile);
            File.Delete(AppliedNotesFile);
            return t;
        }
        catch { return null; }
    }

    /// <summary>Attend la fin de l'ancienne instance (argument --after-update &lt;pid&gt;).</summary>
    public static void WaitForPreviousInstance(string[] args)
    {
        int i = Array.IndexOf(args, "--after-update");
        if (i < 0 || i + 1 >= args.Length || !int.TryParse(args[i + 1], out int pid)) return;
        try { using var p = Process.GetProcessById(pid); p.WaitForExit(15000); }
        catch { /* déjà terminée */ }
    }

    private static void CleanupOldExes()
    {
        Task.Run(async () =>
        {
            for (int attempt = 0; attempt < 10; attempt++)
            {
                bool remaining = false;
                try
                {
                    foreach (var f in Directory.EnumerateFiles(ExeDir, "ToolHub.old*.exe"))
                        try { File.Delete(f); } catch { remaining = true; }
                }
                catch { return; }
                if (!remaining) return;
                await Task.Delay(2000);
            }
        });
    }

    public void Dispose()
    {
        _watcher?.Dispose();
        _debounce.Dispose();
    }
}
