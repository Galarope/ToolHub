using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ToolHub.Core;

public static class AppPaths
{
    // TOOLHUB_DATA permet d'isoler les données (tests) ; sinon %AppData% / %LocalAppData%.
    private static readonly string? Override = Environment.GetEnvironmentVariable("TOOLHUB_DATA") is { Length: > 0 } d ? d : null;
    public static string DataDir { get; } = Override ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ToolHub");
    public static string LocalDir { get; } = Override is null ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ToolHub") : Path.Combine(Override, "local");
    public static string FfmpegDir => Path.Combine(LocalDir, "ffmpeg");
    public static string LogFile => Path.Combine(LocalDir, "toolhub.log");
    public static string TempDir => Path.Combine(Path.GetTempPath(), "ToolHub");

    public static string ExePath => Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "ToolHub.exe");

    public static string Downloads
    {
        get
        {
            try
            {
                // FOLDERID_Downloads
                var id = new Guid("374DE290-123F-4565-9164-39C4925E467B");
                if (SHGetKnownFolderPath(id, 0, IntPtr.Zero, out var p) == 0) return p;
            }
            catch { }
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        }
    }

    [System.Runtime.InteropServices.DllImport("shell32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int SHGetKnownFolderPath([System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.LPStruct)] Guid rfid, uint dwFlags, IntPtr hToken, out string pszPath);

    public static void EnsureCreated()
    {
        Directory.CreateDirectory(DataDir);
        Directory.CreateDirectory(LocalDir);
        Directory.CreateDirectory(TempDir);
    }
}

/// <summary>Lecture/écriture JSON atomique dans le dossier de données.</summary>
public static class JsonStore
{
    public static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() },
        PropertyNameCaseInsensitive = true,
    };

    private static readonly object Gate = new();

    public static T Load<T>(string fileName) where T : new()
    {
        var path = Path.Combine(AppPaths.DataDir, fileName);
        try
        {
            if (File.Exists(path))
                return JsonSerializer.Deserialize<T>(File.ReadAllText(path), Options) ?? new T();
        }
        catch (Exception ex)
        {
            Log.Error($"Lecture de {fileName} impossible, valeurs par défaut utilisées", ex);
            try { File.Copy(path, path + ".corrompu", true); } catch { }
        }
        return new T();
    }

    public static void Save<T>(string fileName, T value)
    {
        var path = Path.Combine(AppPaths.DataDir, fileName);
        lock (Gate)
        {
            try
            {
                var tmp = path + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(value, Options));
                File.Move(tmp, path, true);
            }
            catch (Exception ex) { Log.Error($"Écriture de {fileName} impossible", ex); }
        }
    }
}

/// <summary>Regroupe les sauvegardes rapprochées en une seule écriture.</summary>
public sealed class Debouncer(TimeSpan delay, Action action) : IDisposable
{
    private readonly Timer _timer = new(_ => action(), null, Timeout.Infinite, Timeout.Infinite);
    public void Trigger() => _timer.Change(delay, Timeout.InfiniteTimeSpan);
    public void Flush() { _timer.Change(Timeout.Infinite, Timeout.Infinite); action(); }
    public void Dispose() => _timer.Dispose();
}

public static class Log
{
    private static readonly object Gate = new();

    public static void Info(string msg) => Write("INFO", msg);
    public static void Warn(string msg) => Write("WARN", msg);
    public static void Error(string msg, Exception? ex = null) => Write("ERREUR", ex is null ? msg : $"{msg} : {ex}");

    private static void Write(string level, string msg)
    {
        try
        {
            lock (Gate)
            {
                var fi = new FileInfo(AppPaths.LogFile);
                if (fi.Exists && fi.Length > 2_000_000) File.Move(fi.FullName, fi.FullName + ".old", true);
                File.AppendAllText(AppPaths.LogFile, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{level}] {msg}{Environment.NewLine}");
            }
        }
        catch { }
    }
}

public static class Format
{
    public static string Bytes(long bytes)
    {
        string[] u = ["o", "Ko", "Mo", "Go", "To"];
        double v = bytes; int i = 0;
        while (Math.Abs(v) >= 1024 && i < u.Length - 1) { v /= 1024; i++; }
        return i == 0 ? $"{bytes} o" : $"{v:0.##} {u[i]}";
    }

    public static string Duration(TimeSpan t)
    {
        if (t.TotalDays >= 1) return $"{(int)t.TotalDays} j {t.Hours} h";
        if (t.TotalHours >= 1) return $"{(int)t.TotalHours} h {t.Minutes:00} min";
        if (t.TotalMinutes >= 1) return $"{t.Minutes} min {t.Seconds:00} s";
        return $"{t.Seconds} s";
    }

    public static string Number(long n) => n.ToString("N0", System.Globalization.CultureInfo.GetCultureInfo("fr-FR"));

    /// <summary>Nom de fichier unique : « nom (2).ext » si « nom.ext » existe déjà.</summary>
    public static string UniquePath(string path)
    {
        if (!File.Exists(path) && !Directory.Exists(path)) return path;
        var dir = Path.GetDirectoryName(path)!;
        var name = Path.GetFileNameWithoutExtension(path);
        var ext = Path.GetExtension(path);
        for (int i = 2; ; i++)
        {
            var p = Path.Combine(dir, $"{name} ({i}){ext}");
            if (!File.Exists(p) && !Directory.Exists(p)) return p;
        }
    }
}
