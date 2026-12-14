using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.Json;

namespace ToolHub.Core;

/// <summary>
/// Lien entre les lancements de ToolHub.exe (menu clic droit de l'Explorateur, double-clic…) et l'instance
/// qui tourne en administrateur.
/// L'exe démarre sans droits (manifeste asInvoker) : il dépose sa demande dans un dossier « boîte de réception »
/// que l'instance surveille, ou relance ToolHub en administrateur s'il ne tourne pas encore (une seule fenêtre UAC).
/// Ainsi, un clic droit sur 10 fichiers n'affiche pas 10 fenêtres UAC.
/// </summary>
public static class ShellBridge
{
    /// <summary>Une demande plus ancienne est ignorée (UAC refusée, ToolHub lancé bien plus tard…).</summary>
    private static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(2);

    public static string InboxDir => Path.Combine(AppPaths.LocalDir, "inbox");

    /// <summary>Suffixe des objets nommés : le test et chaque dossier de données isolé (TOOLHUB_DATA) ont les leurs.</summary>
    public static string InstanceSuffix(bool selfTest) => selfTest ? ".SelfTest"
        : Environment.GetEnvironmentVariable("TOOLHUB_DATA") is { Length: > 0 } d
            ? "." + Convert.ToHexString(System.IO.Hashing.XxHash32.Hash(System.Text.Encoding.UTF8.GetBytes(d.ToLowerInvariant())))
            : "";

    public static string MutexName(string suffix) => @"Local\ToolHub.SingleInstance" + suffix;

    public static bool IsElevated()
    {
        using var id = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
    }

    /// <summary>Lancement volontairement sans droits (tests) : __COMPAT_LAYER=RunAsInvoker ou --selftest.</summary>
    public static bool StayUnelevated(string[] args) =>
        args.Contains("--selftest") ||
        (Environment.GetEnvironmentVariable("__COMPAT_LAYER") ?? "").Contains("RunAsInvoker", StringComparison.OrdinalIgnoreCase);

    public static bool InstanceExists(string suffix)
    {
        try
        {
            if (Mutex.TryOpenExisting(MutexName(suffix), out var m)) { m.Dispose(); return true; }
            return false;
        }
        catch (UnauthorizedAccessException) { return true; } // créé par l'instance administrateur
        catch { return false; }
    }

    public static bool HasAction(string[] args) => args.Contains("--action");

    /// <summary>Dépose une demande (les arguments de la ligne de commande) pour l'instance en cours.</summary>
    public static void WriteRequest(string[] args)
    {
        Directory.CreateDirectory(InboxDir);
        var name = $"{DateTime.UtcNow.Ticks}-{Environment.ProcessId}";
        var tmp = Path.Combine(InboxDir, name + ".tmp");
        File.WriteAllText(tmp, JsonSerializer.Serialize(args));
        File.Move(tmp, Path.Combine(InboxDir, name + ".req"), true);
    }

    /// <summary>
    /// Processus lancé sans droits : transmet la demande à l'instance administrateur, ou la démarre.
    /// Retourne quand ce processus peut se fermer.
    /// </summary>
    public static void ForwardFromUnelevated(string[] args)
    {
        string suffix = InstanceSuffix(false);
        bool action = HasAction(args);
        // L'instance administrateur pourra passer au premier plan (sinon Windows bloque l'activation).
        AllowSetForegroundWindow(ASFW_ANY);

        if (action) WriteRequest(args);
        if (InstanceExists(suffix))
        {
            if (!action) WriteRequest(["--show", .. args]);
            return;
        }

        // ToolHub ne tourne pas : un seul des processus lancés en même temps (sélection multiple) le démarre.
        using var launcher = new Mutex(true, @"Local\ToolHub.Launcher" + suffix, out bool first);
        if (!first) return;
        try
        {
            var startArgs = action ? "--minimized --from-shell" : string.Join(" ", args.Select(Quote));
            Process.Start(new ProcessStartInfo(AppPaths.ExePath, startArgs) { UseShellExecute = true, Verb = "runas", WorkingDirectory = Path.GetDirectoryName(AppPaths.ExePath) });
        }
        catch (Win32Exception)
        {
            // UAC refusée : on oublie les demandes de ce lancement.
            ClearInbox();
            return;
        }
        // On garde le verrou le temps que l'instance démarre, pour que les autres processus ne relancent pas l'UAC.
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < TimeSpan.FromSeconds(90) && !InstanceExists(suffix)) Thread.Sleep(150);
    }

    private static string Quote(string a) => a.Contains(' ') || a.Length == 0 ? "\"" + a + "\"" : a;

    private static void ClearInbox()
    {
        try { foreach (var f in Directory.EnumerateFiles(InboxDir, "*.req")) File.Delete(f); } catch { }
    }

    // ---------- Côté instance ----------
    private static FileSystemWatcher? _watcher;
    private static Debouncer? _scan;

    /// <summary>Traite les demandes déjà déposées puis surveille la boîte de réception.</summary>
    public static void StartInbox(Action<string[]> handler)
    {
        if (_watcher is not null) return;
        Directory.CreateDirectory(InboxDir);
        var dispatcher = System.Windows.Application.Current.Dispatcher;
        _scan = new Debouncer(TimeSpan.FromMilliseconds(120), () =>
        {
            foreach (var args in TakeRequests()) dispatcher.BeginInvoke(() => handler(args));
        });
        _watcher = new FileSystemWatcher(InboxDir, "*.req") { NotifyFilter = NotifyFilters.FileName, EnableRaisingEvents = true };
        _watcher.Created += (_, _) => _scan.Trigger();
        _watcher.Renamed += (_, _) => _scan.Trigger();
        _scan.Trigger();
    }

    public static void StopInbox()
    {
        _watcher?.Dispose();
        _scan?.Dispose();
    }

    private static readonly object Gate = new();

    private static List<string[]> TakeRequests()
    {
        var result = new List<string[]>();
        lock (Gate)
        {
            IEnumerable<string> files;
            try { files = Directory.EnumerateFiles(InboxDir, "*.req").OrderBy(f => f, StringComparer.Ordinal).ToList(); }
            catch { return result; }
            foreach (var f in files)
            {
                try
                {
                    var name = Path.GetFileNameWithoutExtension(f);
                    bool fresh = long.TryParse(name.Split('-')[0], out var ticks) && DateTime.UtcNow - new DateTime(ticks, DateTimeKind.Utc) < MaxAge;
                    var args = fresh ? JsonSerializer.Deserialize<string[]>(File.ReadAllText(f)) : null;
                    File.Delete(f);
                    if (args is { Length: > 0 }) result.Add(args);
                }
                catch (IOException) { _scan?.Trigger(); } // encore en cours d'écriture
                catch (Exception ex) { Log.Error("Lecture d'une demande de l'Explorateur", ex); try { File.Delete(f); } catch { } }
            }
        }
        return result;
    }

    private const int ASFW_ANY = -1;
    [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(int dwProcessId);
}
