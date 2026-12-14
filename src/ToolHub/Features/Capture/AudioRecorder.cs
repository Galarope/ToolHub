using System.Diagnostics;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using ToolHub.Core;

namespace ToolHub.Features.Capture;

/// <summary>
/// Enregistre le son pendant une capture vidéo : le son du PC (WASAPI loopback, ce que vous entendez)
/// et/ou le micro, chacun dans un fichier WAV. FFmpeg les fusionne ensuite avec la vidéo.
/// </summary>
public sealed class AudioRecorder : IDisposable
{
    private sealed class Track : IDisposable
    {
        private readonly IWaveIn _capture;
        private readonly WaveFileWriter _writer;
        private readonly Stopwatch _clock;
        private readonly bool _fillGaps;
        private long _written;
        private readonly object _lock = new();
        public string Path { get; }

        public Track(IWaveIn capture, string path, Stopwatch clock, bool fillGaps)
        {
            _capture = capture;
            _clock = clock;
            _fillGaps = fillGaps;
            Path = path;
            _writer = new WaveFileWriter(path, capture.WaveFormat);
            capture.DataAvailable += OnData;
        }

        public void Start() => _capture.StartRecording();

        private void OnData(object? sender, WaveInEventArgs e)
        {
            lock (_lock)
            {
                // Le son du PC n'envoie rien pendant les silences : on comble avec du silence pour rester calé sur la vidéo.
                if (_fillGaps) PadTo(_clock.Elapsed, slack: TimeSpan.FromMilliseconds(40), incoming: e.BytesRecorded);
                _writer.Write(e.Buffer, 0, e.BytesRecorded);
                _written += e.BytesRecorded;
            }
        }

        private void PadTo(TimeSpan at, TimeSpan slack, int incoming = 0)
        {
            var f = _writer.WaveFormat;
            long expected = (long)(at.TotalSeconds * f.AverageBytesPerSecond);
            long missing = expected - (_written + incoming) - (long)(slack.TotalSeconds * f.AverageBytesPerSecond);
            if (missing <= 0) return;
            missing -= missing % f.BlockAlign;
            var zeros = new byte[Math.Min(missing, f.AverageBytesPerSecond)];
            while (missing > 0)
            {
                int n = (int)Math.Min(missing, zeros.Length);
                _writer.Write(zeros, 0, n);
                _written += n;
                missing -= n;
            }
        }

        public void Stop()
        {
            try { _capture.StopRecording(); } catch { }
            Thread.Sleep(80);   // laisse arriver le dernier paquet
            lock (_lock)
            {
                if (_fillGaps) PadTo(_clock.Elapsed, TimeSpan.Zero);
                _writer.Flush();
            }
        }

        public void Dispose()
        {
            _capture.DataAvailable -= OnData;
            try { _capture.Dispose(); } catch { }
            lock (_lock) _writer.Dispose();
        }
    }

    private readonly List<Track> _tracks = [];
    private readonly Stopwatch _clock = new();

    /// <summary>Instant (horloge Stopwatch) où l'audio a commencé.</summary>
    public long StartTimestamp { get; private set; }
    public string? SystemFile { get; private set; }
    public string? MicFile { get; private set; }
    public List<string> Problems { get; } = [];

    public void Start(bool system, bool mic, string folder, string baseName)
    {
        Directory.CreateDirectory(folder);
        if (system)
        {
            try
            {
                var t = new Track(new WasapiLoopbackCapture(), Path.Combine(folder, baseName + "_pc.wav"), _clock, fillGaps: true);
                _tracks.Add(t);
                SystemFile = t.Path;
            }
            catch (Exception ex) { Problems.Add("son du PC"); Log.Error("Capture du son du PC", ex); }
        }
        if (mic)
        {
            try
            {
                using var en = new MMDeviceEnumerator();
                var dev = en.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Console);
                var t = new Track(new WasapiCapture(dev), Path.Combine(folder, baseName + "_micro.wav"), _clock, fillGaps: true);
                _tracks.Add(t);
                MicFile = t.Path;
            }
            catch (Exception ex) { Problems.Add("micro"); Log.Error("Capture du micro", ex); }
        }

        _clock.Start();
        StartTimestamp = Stopwatch.GetTimestamp();
        foreach (var t in _tracks.ToList())
        {
            try { t.Start(); }
            catch (Exception ex)
            {
                Log.Error("Démarrage de l'audio", ex);
                Problems.Add(t.Path == MicFile ? "micro" : "son du PC");
                if (t.Path == MicFile) MicFile = null; else SystemFile = null;
                t.Dispose();
                _tracks.Remove(t);
            }
        }
    }

    public void Stop()
    {
        foreach (var t in _tracks) t.Stop();
        foreach (var t in _tracks) t.Dispose();
        _tracks.Clear();
        _clock.Stop();
    }

    public void Dispose() => Stop();
}
