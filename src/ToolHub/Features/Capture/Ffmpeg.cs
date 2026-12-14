using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using ToolHub.Core;

namespace ToolHub.Features.Capture;

/// <summary>Localise ou télécharge FFmpeg (une seule fois) dans le dossier de données local.</summary>
public static class Ffmpeg
{
    private static readonly string[] Sources =
    [
        "https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip",
        "https://github.com/BtbN/FFmpeg-Builds/releases/download/latest/ffmpeg-master-latest-win64-gpl.zip",
    ];

    private static Task<string?>? _download;

    public static event Action<double>? DownloadProgress;
    public static bool IsDownloading => _download is { IsCompleted: false };

    public static string LocalPath => Path.Combine(AppPaths.FfmpegDir, "ffmpeg.exe");

    public static string? Find()
    {
        if (File.Exists(LocalPath)) return LocalPath;
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var p = Path.Combine(dir.Trim(), "ffmpeg.exe");
                if (File.Exists(p)) return p;
            }
            catch { }
        }
        return null;
    }

    public static Task<string?> EnsureAsync()
    {
        var existing = Find();
        if (existing is not null) return Task.FromResult<string?>(existing);
        return _download ??= DownloadAsync().ContinueWith(t => { var r = t.Result; if (r is null) _download = null; return r; });
    }

    private static async Task<string?> DownloadAsync()
    {
        App.Tray.Notify("Téléchargement de FFmpeg", "Nécessaire une seule fois pour la capture vidéo (environ 100 Mo).");
        Directory.CreateDirectory(AppPaths.FfmpegDir);
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(15) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("ToolHub/1.0");
        foreach (var url in Sources)
        {
            var zip = Path.Combine(AppPaths.TempDir, "ffmpeg-download.zip");
            try
            {
                using (var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead))
                {
                    resp.EnsureSuccessStatusCode();
                    long total = resp.Content.Headers.ContentLength ?? 0;
                    await using var src = await resp.Content.ReadAsStreamAsync();
                    await using var dst = File.Create(zip);
                    var buf = new byte[1 << 16];
                    long read = 0; int n; double last = 0;
                    while ((n = await src.ReadAsync(buf)) > 0)
                    {
                        await dst.WriteAsync(buf.AsMemory(0, n));
                        read += n;
                        if (total > 0)
                        {
                            double p = (double)read / total;
                            if (p - last > 0.01) { last = p; DownloadProgress?.Invoke(p); }
                        }
                    }
                }
                using (var archive = ZipFile.OpenRead(zip))
                {
                    var entry = archive.Entries.FirstOrDefault(e => e.FullName.EndsWith("bin/ffmpeg.exe", StringComparison.OrdinalIgnoreCase))
                        ?? throw new InvalidDataException("ffmpeg.exe introuvable dans l'archive");
                    entry.ExtractToFile(LocalPath, true);
                }
                DownloadProgress?.Invoke(1);
                Log.Info("FFmpeg téléchargé depuis " + url);
                return LocalPath;
            }
            catch (Exception ex) { Log.Error("Téléchargement de FFmpeg depuis " + url, ex); }
            finally { try { File.Delete(zip); } catch { } }
        }
        DownloadProgress?.Invoke(0);
        App.Tray.Notify("FFmpeg indisponible", "Le téléchargement a échoué. Vérifiez la connexion, ou placez ffmpeg.exe dans " + AppPaths.FfmpegDir, warning: true);
        return null;
    }

    /// <summary>Lance FFmpeg et attend la fin. Retourne le code de sortie et les erreurs.</summary>
    public static Task<(int code, string errors)> RunAsync(string args, CancellationToken ct = default) => RunAsync(args, null, ct);

    /// <summary>
    /// Variante avec suivi : ajoute « -progress pipe:1 » et rapporte la position encodée (en secondes) à chaque mise à jour.
    /// </summary>
    public static async Task<(int code, string errors)> RunAsync(string args, Action<double>? progressSeconds, CancellationToken ct = default)
    {
        var exe = Find() ?? throw new FileNotFoundException("FFmpeg introuvable");
        if (progressSeconds is not null) args = "-progress pipe:1 -nostats " + args;
        var psi = new ProcessStartInfo(exe, args)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true,
        };
        using var p = Process.Start(psi)!;
        var err = new StringBuilder();
        p.ErrorDataReceived += (_, e) => { if (e.Data is not null && err.Length < 8000) err.AppendLine(e.Data); };
        p.OutputDataReceived += (_, e) =>
        {
            // « out_time_us=12345678 » (microsecondes ; « out_time_ms » aussi, malgré son nom).
            if (progressSeconds is null || e.Data is null || !e.Data.StartsWith("out_time_")) return;
            int eq = e.Data.IndexOf('=');
            if (eq > 0 && long.TryParse(e.Data.AsSpan(eq + 1), out var us) && us >= 0) progressSeconds(us / 1_000_000.0);
        };
        p.BeginErrorReadLine();
        p.BeginOutputReadLine();
        try { await p.WaitForExitAsync(ct); }
        catch (OperationCanceledException) { try { p.Kill(true); } catch { } throw; }
        return (p.ExitCode, err.ToString());
    }
}
