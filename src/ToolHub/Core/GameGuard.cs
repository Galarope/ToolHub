using System.Diagnostics;

namespace ToolHub.Core;

/// <summary>
/// Bloque l'auto-clicker et les macros quand un jeu protégé par un anti-cheat est au premier plan.
/// ToolHub n'utilise ni pilote ni injection, et ne lit pas la mémoire des jeux. Le blocage évite en plus
/// d'envoyer des clics simulés dans un jeu où c'est interdit.
/// </summary>
public sealed class GameGuard(GameGuardSettings settings)
{
    private uint _cachedPid;
    private string _cachedName = "";

    public string ForegroundProcessName()
    {
        var hwnd = Native.GetForegroundWindow();
        if (hwnd == IntPtr.Zero) return "";
        Native.GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == _cachedPid) return _cachedName;
        try
        {
            using var p = Process.GetProcessById((int)pid);
            _cachedName = p.ProcessName;
        }
        catch { _cachedName = ""; }
        _cachedPid = pid;
        return _cachedName;
    }

    /// <summary>Retourne le nom du jeu protégé au premier plan, ou null.</summary>
    public string? BlockingGame()
    {
        if (!settings.Enabled) return null;
        var name = ForegroundProcessName();
        if (name.Length == 0) return null;
        foreach (var p in settings.Processes)
        {
            var n = p.Trim();
            if (n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) n = n[..^4];
            if (n.Length > 0 && n.Equals(name, StringComparison.OrdinalIgnoreCase)) return name;
        }
        return null;
    }

    /// <summary>Jeux protégés actuellement lancés (même en arrière-plan), pour information.</summary>
    public List<string> RunningProtectedGames()
    {
        var set = new HashSet<string>(settings.Processes.Select(p => p.Trim().Replace(".exe", "", StringComparison.OrdinalIgnoreCase)), StringComparer.OrdinalIgnoreCase);
        var found = new List<string>();
        foreach (var p in Process.GetProcesses())
        {
            try { if (set.Contains(p.ProcessName)) found.Add(p.ProcessName); }
            catch { }
            finally { p.Dispose(); }
        }
        return found.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }
}
