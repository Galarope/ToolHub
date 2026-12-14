using System.Globalization;
using System.Text.RegularExpressions;
using ToolHub.Core;
using ToolHub.Features.Capture;

namespace ToolHub.Features.Video;

/// <summary>Caractéristiques d'une vidéo, lues dans la sortie de « ffmpeg -i ».</summary>
public sealed record MediaInfo(TimeSpan Duration, int Width, int Height, double Fps, string? VideoCodec, string? AudioCodec)
{
    public bool HasVideo => VideoCodec is not null;
    public bool HasAudio => AudioCodec is not null;
}

/// <summary>Une opération sur une vidéo : plage à garder et options.</summary>
public sealed record VideoJob
{
    public required string Input { get; init; }
    public required MediaInfo Info { get; init; }
    public TimeSpan Start { get; init; }
    /// <summary>Fin de la plage ; zéro ou au-delà de la durée = jusqu'à la fin.</summary>
    public TimeSpan End { get; init; }
    public bool Mute { get; init; }
    public bool FastCut { get; init; }
    public double TargetMb { get; init; } = 10;
    public AudioOutput AudioFormat { get; init; } = AudioOutput.Mp3;
    public int GifFps { get; init; } = 15;
    public int GifWidth { get; init; } = 640;

    public TimeSpan RangeEnd => End <= Start || End > Info.Duration ? Info.Duration : End;
    public TimeSpan Length => RangeEnd - Start;
}

/// <summary>Plan de compression calculé pour une taille visée.</summary>
public sealed record CompressionPlan(int VideoKbps, int AudioKbps, int? ScaleTo, bool ScaleWidth, int? Fps)
{
    public string Describe(MediaInfo info)
    {
        string res = ScaleTo is { } s ? (ScaleWidth ? $"{s} px de large" : $"{s}p") : $"{Math.Min(info.Width, info.Height)}p (taille d'origine)";
        return $"Vidéo ≈ {VideoKbps:N0} kb/s, {res}" + (Fps is { } f ? $", {f} i/s" : "") + (AudioKbps > 0 ? $", son {AudioKbps} kb/s" : ", sans son");
    }
}

/// <summary>Couper, compresser sous une taille, extraire le son, créer un GIF (avec FFmpeg).</summary>
public static class VideoTools
{
    public static readonly string[] Extensions = [".mp4", ".mkv", ".webm", ".mov", ".avi", ".m4v", ".wmv", ".flv", ".ts", ".mts", ".m2ts", ".3gp", ".mpg", ".mpeg"];

    public static bool IsVideo(string path) => Extensions.Contains(Path.GetExtension(path).ToLowerInvariant());

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static string Sec(TimeSpan t) => t.TotalSeconds.ToString("0.###", Inv);

    // ---------- Analyse ----------
    public static async Task<MediaInfo> ProbeAsync(string path, CancellationToken ct = default)
    {
        // Sans fichier de sortie, ffmpeg s'arrête en erreur après avoir décrit l'entrée : c'est ce qu'on lit.
        var (_, text) = await Ffmpeg.RunAsync($"-hide_banner -nostdin -i \"{path}\"", ct);
        return ParseInfo(text);
    }

    public static MediaInfo ParseInfo(string text)
    {
        var dur = TimeSpan.Zero;
        var m = Regex.Match(text, @"Duration: (\d+):(\d{2}):(\d{2}(?:\.\d+)?)");
        if (m.Success)
            dur = TimeSpan.FromHours(int.Parse(m.Groups[1].Value)) + TimeSpan.FromMinutes(int.Parse(m.Groups[2].Value))
                + TimeSpan.FromSeconds(double.Parse(m.Groups[3].Value, Inv));

        string? vcodec = null, acodec = null;
        int w = 0, h = 0; double fps = 0;
        foreach (var line in text.Split('\n'))
        {
            if (!line.Contains("Stream #")) continue;
            var v = Regex.Match(line, @"Video: (\w+)");
            if (v.Success && vcodec is null && !line.Contains("attached pic"))
            {
                vcodec = v.Groups[1].Value;
                var size = Regex.Match(line, @", (\d{2,5})x(\d{2,5})");
                if (size.Success) { w = int.Parse(size.Groups[1].Value); h = int.Parse(size.Groups[2].Value); }
                var f = Regex.Match(line, @", ([\d.]+) (?:fps|tbr)");
                if (f.Success) fps = double.Parse(f.Groups[1].Value, Inv);
                // Vidéo filmée en portrait sur téléphone : rotation indiquée à part.
                if (Regex.IsMatch(text, @"rotate\s*:\s*-?90|rotation of -?90")) (w, h) = (h, w);
            }
            var a = Regex.Match(line, @"Audio: (\w+)");
            if (a.Success && acodec is null) acodec = a.Groups[1].Value;
        }
        if (vcodec is null && acodec is null && !m.Success)
            throw new InvalidDataException("Ce fichier n'est pas une vidéo lisible par FFmpeg.");
        return new MediaInfo(dur, w, h, fps, vcodec, acodec);
    }

    // ---------- Compression ----------
    /// <summary>Taille visée en octets (1 Mo = 1 000 000 o, comme l'affichent Discord et la plupart des sites).</summary>
    public static long TargetBytes(double mb) => (long)(mb * 1_000_000);

    /// <summary>Débit moyen de la source (vidéo + son), en kb/s.</summary>
    public static double SourceKbps(string path, MediaInfo info) =>
        info.Duration > TimeSpan.Zero ? new FileInfo(path).Length * 8 / 1000.0 / info.Duration.TotalSeconds : double.MaxValue;

    /// <param name="sourceKbps">Débit de la source : on ne vise jamais plus (la vidéo grossirait sans gagner en qualité).</param>
    public static CompressionPlan PlanCompression(MediaInfo info, TimeSpan length, double targetMb, bool mute, double sourceKbps = double.MaxValue)
    {
        double seconds = Math.Max(0.5, length.TotalSeconds);
        // Marge de 4 % pour l'enveloppe du fichier MP4.
        double totalKbps = TargetBytes(targetMb) * 8 / 1000.0 / seconds * 0.96;
        int audio = mute || !info.HasAudio ? 0 : totalKbps >= 1000 ? 128 : totalKbps >= 400 ? 96 : 64;
        int video = (int)Math.Min(totalKbps - audio, sourceKbps - audio);
        if (totalKbps - audio < 80)
            throw new InvalidOperationException(
                $"La vidéo est trop longue pour tenir dans {targetMb:0.#} Mo ({Format.Duration(length)}). Coupez-la, ou choisissez une taille plus grande.");
        video = Math.Max(80, video);

        // Moins de débit = image plus petite, sinon la vidéo devient floue et pleine de blocs.
        int cap = video >= 4500 ? int.MaxValue : video >= 2200 ? 1080 : video >= 1100 ? 720 : video >= 550 ? 480 : 360;
        bool portrait = info.Height > info.Width;
        int shortSide = portrait ? info.Width : info.Height;
        int? scale = shortSide > cap ? cap : null;
        int? fps = info.Fps > 31 && video < 2500 ? 30 : null;
        return new CompressionPlan(video, audio, scale, portrait, fps);
    }

    // ---------- Exécution ----------
    /// <summary>Lance l'opération et retourne le fichier créé. progress reçoit une valeur de 0 à 1.</summary>
    public static async Task<string> RunAsync(VideoAction action, VideoJob job, Action<double>? progress, CancellationToken ct)
    {
        if (await Ffmpeg.EnsureAsync() is null) throw new InvalidOperationException("FFmpeg n'a pas pu être installé.");
        var dir = Path.GetDirectoryName(job.Input)!;
        var name = Path.GetFileNameWithoutExtension(job.Input);
        double total = Math.Max(0.1, job.Length.TotalSeconds);
        // Durée inconnue (flux sans index) : pas de « -t », on va jusqu'au bout.
        string range = job.Info.Duration > TimeSpan.Zero
            ? $"-ss {Sec(job.Start)} -i \"{job.Input}\" -t {Sec(job.Length)}"
            : $"-ss {Sec(job.Start)} -i \"{job.Input}\"";
        if (action == VideoAction.Compresser && job.Info.Duration <= TimeSpan.Zero)
            throw new InvalidOperationException("La durée de cette vidéo est inconnue : impossible de viser une taille.");
        const string head = "-hide_banner -nostdin -y -loglevel error";
        string output = "";
        try
        {
            switch (action)
            {
                case VideoAction.Couper:
                {
                    if (!job.Info.HasVideo) throw new InvalidOperationException("Ce fichier ne contient pas d'image.");
                    if (job.FastCut)
                    {
                        var ext = Path.GetExtension(job.Input).ToLowerInvariant();
                        output = Format.UniquePath(Path.Combine(dir, $"{name}_extrait{ext}"));
                        string audio = job.Mute || !job.Info.HasAudio ? "-an" : "-map 0:a:0";
                        await Run($"{head} {range} -map 0:v:0 {audio} -c copy -avoid_negative_ts make_zero \"{output}\"", 0, 1);
                    }
                    else
                    {
                        output = Format.UniquePath(Path.Combine(dir, $"{name}_extrait.mp4"));
                        await Run($"{head} {range} -map 0:v:0 {AudioMap(job, "aac -b:a 192k")} -c:v libx264 -preset veryfast -crf 18 -pix_fmt yuv420p -movflags +faststart \"{output}\"", 0, 1);
                    }
                    break;
                }
                case VideoAction.Compresser:
                {
                    if (!job.Info.HasVideo) throw new InvalidOperationException("Ce fichier ne contient pas d'image.");
                    if (job.Start == TimeSpan.Zero && job.RangeEnd >= job.Info.Duration && new FileInfo(job.Input).Length <= TargetBytes(job.TargetMb))
                        throw new InvalidOperationException($"La vidéo fait déjà moins de {job.TargetMb:0.#} Mo : rien à compresser.");
                    var plan = PlanCompression(job.Info, job.Length, job.TargetMb, job.Mute, SourceKbps(job.Input, job.Info));
                    output =Format.UniquePath(Path.Combine(dir, $"{name}_{job.TargetMb:0.#}Mo.mp4"));
                    var filters = new List<string>();
                    if (plan.Fps is { } f) filters.Add($"fps={f}");
                    if (plan.ScaleTo is { } s) filters.Add(plan.ScaleWidth ? $"scale={s}:-2" : $"scale=-2:{s}");
                    string vf = filters.Count > 0 ? $"-vf \"{string.Join(',', filters)}\"" : "";
                    string log = Path.Combine(AppPaths.TempDir, $"x264-{Guid.NewGuid():N}");
                    string audio = plan.AudioKbps > 0 ? $"-map 0:a:0 -c:a aac -b:a {plan.AudioKbps}k" : "-an";
                    try
                    {
                        // Deux passes : la première mesure la vidéo, la seconde répartit le débit pour tomber sur la taille visée.
                        await Run($"{head} {range} -map 0:v:0 {vf} -c:v libx264 -preset medium -b:v {plan.VideoKbps}k -pass 1 -passlogfile \"{log}\" -an -f null NUL", 0, 0.5);
                        int kbps = plan.VideoKbps;
                        long target = TargetBytes(job.TargetMb);
                        for (int attempt = 0; ; attempt++)
                        {
                            await Run($"{head} {range} -map 0:v:0 {audio} {vf} -c:v libx264 -preset medium -b:v {kbps}k -pass 2 -passlogfile \"{log}\" -pix_fmt yuv420p -movflags +faststart \"{output}\"", 0.5, 1);
                            long size = new FileInfo(output).Length;
                            if (size <= target || attempt >= 2) break;
                            // Un peu trop gros : on refait la seconde passe avec moins de débit.
                            kbps = (int)(kbps * (target - plan.AudioKbps * 125.0 * total) / Math.Max(1, size - plan.AudioKbps * 125.0 * total) * 0.95);
                            if (kbps < 60) break;
                        }
                    }
                    finally
                    {
                        foreach (var passFile in Directory.EnumerateFiles(AppPaths.TempDir, Path.GetFileName(log) + "*")) try { File.Delete(passFile); } catch { }
                    }
                    break;
                }
                case VideoAction.ExtraireLeSon:
                {
                    if (!job.Info.HasAudio) throw new InvalidOperationException("Cette vidéo n'a pas de son.");
                    var (ext, codec) = job.AudioFormat switch
                    {
                        AudioOutput.M4a => (".m4a", job.Info.AudioCodec == "aac" ? "-c:a copy" : "-c:a aac -b:a 192k"),
                        AudioOutput.Wav => (".wav", "-c:a pcm_s16le"),
                        _ => (".mp3", "-c:a libmp3lame -q:a 2"),
                    };
                    output = Format.UniquePath(Path.Combine(dir, name + ext));
                    await Run($"{head} {range} -map 0:a:0 -vn {codec} \"{output}\"", 0, 1);
                    break;
                }
                case VideoAction.Gif:
                {
                    if (!job.Info.HasVideo) throw new InvalidOperationException("Ce fichier ne contient pas d'image.");
                    output = Format.UniquePath(Path.Combine(dir, name + ".gif"));
                    // Palette calculée sur l'extrait : couleurs fidèles, sans le grain du GIF par défaut.
                    string vf = $"fps={job.GifFps},scale='min({job.GifWidth},iw)':-1:flags=lanczos,split[a][b];[a]palettegen=stats_mode=diff[p];[b][p]paletteuse=dither=bayer:bayer_scale=5:diff_mode=rectangle";
                    await Run($"{head} {range} -map 0:v:0 -vf \"{vf}\" -loop 0 \"{output}\"", 0, 1);
                    break;
                }
            }
        }
        catch
        {
            if (output.Length > 0) try { File.Delete(output); } catch { }
            throw;
        }
        progress?.Invoke(1);
        App.Stats.Add(StatKeys.VideoEdits);
        return output;

        async Task Run(string args, double from, double to)
        {
            var (code, errors) = await Ffmpeg.RunAsync(args, s => progress?.Invoke(from + (to - from) * Math.Clamp(s / total, 0, 1)), ct);
            if (code != 0)
            {
                Log.Error($"FFmpeg ({code}) : {args}\n{errors}");
                var last = errors.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault();
                throw new InvalidOperationException("FFmpeg a échoué" + (last is null ? "." : " : " + last));
            }
        }
    }

    private static string AudioMap(VideoJob job, string codec) => job.Mute || !job.Info.HasAudio ? "-an" : $"-map 0:a:0 -c:a {codec}";

    // ---------- Temps « 1:23.4 » ----------
    public static string FormatTime(TimeSpan t)
    {
        if (t < TimeSpan.Zero) t = TimeSpan.Zero;
        return t.TotalHours >= 1
            ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}.{t.Milliseconds / 100}"
            : $"{(int)t.TotalMinutes}:{t.Seconds:00}.{t.Milliseconds / 100}";
    }

    /// <summary>Accepte « 75 », « 75,5 », « 1:15 », « 1:15.5 », « 0:01:15 ».</summary>
    public static bool TryParseTime(string text, out TimeSpan value)
    {
        value = TimeSpan.Zero;
        var parts = text.Trim().Replace(',', '.').Split(':');
        if (parts.Length is 0 or > 3) return false;
        double total = 0;
        foreach (var p in parts)
        {
            if (!double.TryParse(p, NumberStyles.Float, Inv, out var v) || v < 0) return false;
            total = total * 60 + v;
        }
        value = TimeSpan.FromSeconds(total);
        return true;
    }
}
