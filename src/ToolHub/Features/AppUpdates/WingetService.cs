using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using ToolHub.Core;

namespace ToolHub.Features.AppUpdates;

public enum UpdateState { None, Waiting, Running, Done, Failed }

/// <summary>Un logiciel pour lequel winget propose une nouvelle version.</summary>
public sealed partial class AppUpdate : ObservableObject
{
    public string Name { get; init; } = "";
    public string Id { get; init; } = "";
    public string Version { get; init; } = "";
    public string Available { get; init; } = "";
    public string Source { get; init; } = "";
    /// <summary>Épinglé dans winget : il ne se met à jour que si on le force.</summary>
    public bool Pinned { get; init; }
    /// <summary>Identifiant coupé par winget (trop long) : impossible de le cibler.</summary>
    public bool Truncated => Id.EndsWith('…');

    [ObservableProperty] private bool _isSelected;
    [ObservableProperty] private bool _isIgnored;
    [ObservableProperty] private UpdateState _state;
    [ObservableProperty] private string _status = "";

    public string VersionText => (Version.Length == 0 ? "?" : Version) + "  →  " + Available;
    public bool CanUpdate => !Truncated;
    public string Note => Truncated ? "Identifiant incomplet : mettez-le à jour depuis le logiciel lui-même."
        : Pinned ? "Épinglé dans winget (winget pin) : il sera forcé si vous le sélectionnez."
        : Version.StartsWith('<') ? "Version installée inconnue." : "";
}

public sealed record WingetCheck(List<AppUpdate> Updates, int UnknownCount, string? Error);

public sealed record WingetOutcome(bool Success, bool RebootRequired, string Message);

/// <summary>Pilote winget (le gestionnaire de paquets de Windows) en ligne de commande.</summary>
public static class WingetService
{
    /// <summary>Dernière vérification (gardée pour la page et la palette).</summary>
    public static WingetCheck? Last { get; private set; }
    public static DateTime? LastTime { get; private set; }

    public static async Task<WingetCheck> CheckAsync(bool includeUnknown, CancellationToken ct = default)
    {
        var args = "upgrade --output-locale en-US --accept-source-agreements --disable-interactivity" + (includeUnknown ? " --include-unknown" : "");
        string output;
        int code;
        try { (code, output) = await RunAsync(args, null, ct); }
        catch (Win32Exception)
        {
            return new WingetCheck([], 0, "winget est introuvable. Installez « App Installer » depuis le Microsoft Store.");
        }
        var list = Parse(output);
        int unknown = 0;
        var m = Regex.Match(output, @"(\d+) package\(s\) have version numbers that cannot be determined");
        if (m.Success) unknown = int.Parse(m.Groups[1].Value);
        string? error = null;
        if (list.Count == 0 && code != 0 && !output.Contains("No installed package found matching", StringComparison.OrdinalIgnoreCase)
            && !output.Contains("No available upgrade", StringComparison.OrdinalIgnoreCase))
            error = $"winget a échoué (code 0x{code:X8}) : {LastMeaningfulLine(output)}";
        var ignored = App.Settings.Updates.Ignored;
        foreach (var u in list)
        {
            u.IsIgnored = ignored.Contains(u.Id, StringComparer.OrdinalIgnoreCase);
            u.IsSelected = !u.IsIgnored && !u.Pinned && u.CanUpdate;
        }
        var result = new WingetCheck(list, unknown, error);
        if (error is null) { Last = result; LastTime = DateTime.Now; }
        return result;
    }

    // ---------- Lecture du tableau ----------
    /// <summary>Lignes réelles : les animations de winget (\r) sont retirées.</summary>
    public static List<string> CleanLines(string output)
    {
        var lines = new List<string>();
        foreach (var raw in output.Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw;
            int cr = line.LastIndexOf('\r');
            if (cr >= 0) line = line[(cr + 1)..];
            lines.Add(line.TrimEnd());
        }
        return lines;
    }

    /// <summary>Lit les tableaux de « winget upgrade » d'après la position des colonnes de l'en-tête.</summary>
    public static List<AppUpdate> Parse(string output)
    {
        var lines = CleanLines(output);
        var result = new List<AppUpdate>();
        bool pinnedSection = false;
        for (int i = 1; i < lines.Count; i++)
        {
            if (!IsDashes(lines[i])) continue;
            var header = lines[i - 1];
            // Section en cours (le texte juste au-dessus du tableau)
            var before = "";
            for (int b = i - 2; b >= Math.Max(0, i - 4); b--)
                if (lines[b].Trim().Length > 0) { before = lines[b]; break; }
            pinnedSection = before.Contains("pin", StringComparison.OrdinalIgnoreCase);
            var starts = ColumnStarts(header);
            if (starts.Count < 4) continue;
            for (int j = i + 1; j < lines.Count; j++)
            {
                var row = lines[j];
                if (row.Length == 0 || IsDashes(row)) break;
                if (j + 1 < lines.Count && IsDashes(lines[j + 1])) break; // en-tête du tableau suivant
                if (Regex.IsMatch(row, @"^\d+ (upgrades?|package)") || row.StartsWith("The following", StringComparison.OrdinalIgnoreCase)) break;
                var u = ParseRow(row, starts, pinnedSection);
                if (u is not null && !result.Any(r => r.Id.Equals(u.Id, StringComparison.OrdinalIgnoreCase))) result.Add(u);
            }
        }
        return result;
    }

    private static bool IsDashes(string s) => s.Length >= 10 && s.All(c => c == '-');

    private static List<int> ColumnStarts(string header)
    {
        var starts = new List<int>();
        for (int k = 0; k < header.Length; k++)
            if (header[k] != ' ' && (k == 0 || header[k - 1] == ' ')) starts.Add(k);
        return starts;
    }

    private static AppUpdate? ParseRow(string row, List<int> starts, bool pinned)
    {
        string Col(int c)
        {
            if (c >= starts.Count || starts[c] >= row.Length) return "";
            int end = c + 1 < starts.Count ? Math.Min(starts[c + 1], row.Length) : row.Length;
            return row[starts[c]..end].Trim();
        }
        string name = Col(0), id = Col(1), version = Col(2), available = Col(3), source = starts.Count > 4 ? Col(4) : "";
        bool aligned = id.Length > 0 && !id.Contains(' ') && available.Length > 0 && !available.Contains(' ')
                       && starts[1] > 0 && starts[1] <= row.Length && row[starts[1] - 1] == ' ';
        if (!aligned)
        {
            // Colonnes décalées (caractères larges dans le nom) : on lit depuis la fin.
            var tokens = row.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
            if (tokens.Count < 4) return null;
            int k = tokens.Count - 1;
            source = starts.Count > 4 ? tokens[k--] : "";
            available = tokens[k--];
            version = tokens[k--];
            if (k >= 1 && tokens[k] is "<" or ">") version = tokens[k--] + " " + version;
            if (k < 1) return null;
            id = tokens[k--];
            name = string.Join(' ', tokens.Take(k + 1));
        }
        if (id.Length == 0 || available.Length == 0) return null;
        return new AppUpdate { Name = name.Length > 0 ? name : id, Id = id, Version = version, Available = available, Source = source, Pinned = pinned };
    }

    private static string LastMeaningfulLine(string output) =>
        CleanLines(output).LastOrDefault(l => l.Trim().Length > 3 && !IsDashes(l.Trim()) && !Regex.IsMatch(l, @"^[\s\-\\|/█▒]+$"))?.Trim() ?? "";

    // ---------- Mise à jour ----------
    public static async Task<WingetOutcome> UpgradeAsync(AppUpdate app, Action<string> progress, CancellationToken ct = default)
    {
        var args = $"upgrade --id \"{app.Id}\" --exact --silent --accept-package-agreements --accept-source-agreements --disable-interactivity --output-locale en-US";
        if (app.Source.Length > 0) args += $" --source \"{app.Source}\"";
        if (app.Pinned) args += " --force";
        if (app.Version.StartsWith('<') || app.Version.Equals("Unknown", StringComparison.OrdinalIgnoreCase)) args += " --include-unknown";
        int code;
        string output;
        try
        {
            (code, output) = await RunAsync(args, segment =>
            {
                var s = Describe(segment);
                if (s is not null) progress(s);
            }, ct);
        }
        catch (Win32Exception) { return new WingetOutcome(false, false, "winget introuvable."); }

        bool reboot = output.Contains("restart", StringComparison.OrdinalIgnoreCase) && output.Contains("Successfully installed", StringComparison.OrdinalIgnoreCase)
                      || (uint)code == 0x8A150109 || code == 3010 || code == 1641;
        if (code == 0 || reboot && output.Contains("Successfully installed", StringComparison.OrdinalIgnoreCase))
            return new WingetOutcome(true, reboot, reboot ? "Installé : redémarrage nécessaire" : "À jour");
        string message = (uint)code switch
        {
            0x8A15002B => "Aucune mise à jour applicable (déjà à jour ?)",
            0x8A150101 => "Le logiciel est ouvert : fermez-le puis réessayez",
            0x8A150102 => "Installation déjà en cours ailleurs",
            0x8A150107 or 0x8A150106 => "Espace disque ou mémoire insuffisant",
            0x8A150108 => "Pas de connexion Internet",
            0x8A150014 => "Logiciel introuvable dans winget",
            0x8A15010B => "Annulé par l'installeur",
            0x8A150103 => "Le logiciel a été installé autrement (mise à jour depuis le logiciel lui-même)",
            _ => LastMeaningfulLine(output) is { Length: > 0 } l ? $"Échec (0x{code:X8}) : {l}" : $"Échec (code 0x{code:X8})",
        };
        return new WingetOutcome(false, false, message);
    }

    private static readonly Regex SizeProgress = new(@"([\d.,]+)\s*(KB|MB|GB)\s*/\s*([\d.,]+)\s*(KB|MB|GB)", RegexOptions.Compiled);
    private static readonly Regex PercentProgress = new(@"(\d{1,3})\s*%", RegexOptions.Compiled);

    /// <summary>Traduit une ligne de winget en étape lisible (ou null si rien d'intéressant).</summary>
    public static string? Describe(string segment)
    {
        var s = segment.Trim();
        if (s.Length == 0) return null;
        var m = SizeProgress.Match(s);
        if (m.Success)
        {
            double done = ToMb(m.Groups[1].Value, m.Groups[2].Value), total = ToMb(m.Groups[3].Value, m.Groups[4].Value);
            return total > 0 ? $"Téléchargement {Math.Min(100, done * 100 / total):0} % ({total:0.#} Mo)" : "Téléchargement…";
        }
        if (s.StartsWith("Downloading", StringComparison.OrdinalIgnoreCase)) return "Téléchargement…";
        if (s.Contains("verified installer hash", StringComparison.OrdinalIgnoreCase)) return "Vérification…";
        if (s.StartsWith("Starting package install", StringComparison.OrdinalIgnoreCase)) return "Installation…";
        if (s.StartsWith("Successfully installed", StringComparison.OrdinalIgnoreCase)) return "Installé";
        var p = PercentProgress.Match(s);
        if (p.Success && s.Length < 80 && Regex.IsMatch(s, @"^[\s█▒\d%]+$")) return $"Installation {p.Groups[1].Value} %";
        return null;
    }

    private static double ToMb(string v, string unit)
    {
        double.TryParse(v.Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double x);
        return unit switch { "KB" => x / 1024, "GB" => x * 1024, _ => x };
    }

    /// <summary>Lance winget, lit sa sortie en direct (segments coupés sur \r et \n) et renvoie le code et tout le texte.</summary>
    private static async Task<(int code, string output)> RunAsync(string args, Action<string>? onSegment, CancellationToken ct)
    {
        var psi = new ProcessStartInfo("winget", args)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            CreateNoWindow = true,
        };
        using var p = Process.Start(psi) ?? throw new Win32Exception("winget");
        var all = new StringBuilder();
        var errTask = p.StandardError.ReadToEndAsync(ct);
        var buf = new char[4096];
        var seg = new StringBuilder();
        using var reg = ct.Register(() => { try { if (!p.HasExited) p.Kill(true); } catch { } });
        int n;
        while ((n = await p.StandardOutput.ReadAsync(buf.AsMemory(), ct)) > 0)
        {
            all.Append(buf, 0, n);
            if (onSegment is null) continue;
            for (int i = 0; i < n; i++)
            {
                char c = buf[i];
                if (c is '\r' or '\n') { if (seg.Length > 0) { onSegment(seg.ToString()); seg.Clear(); } }
                else seg.Append(c);
            }
        }
        if (seg.Length > 0) onSegment?.Invoke(seg.ToString());
        await p.WaitForExitAsync(ct);
        all.Append(await errTask);
        return (p.ExitCode, all.ToString());
    }
}
