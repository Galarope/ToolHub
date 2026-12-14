using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ToolHub.Core;

namespace ToolHub.Features.ClipHistory;

/// <summary>Contenu lu dans le presse-papiers, avant son ajout à l'historique.</summary>
public sealed record ClipSnapshot(ClipKind Kind, string Text = "", string? Html = null, string? Rtf = null, string[]? Files = null, BitmapSource? Image = null, string Source = "");

/// <summary>
/// Historique du presse-papiers : Windows prévient (AddClipboardFormatListener) à chaque copie,
/// on lit alors le contenu. Les gestionnaires de mots de passe marquent leurs copies : elles sont ignorées.
/// </summary>
public sealed class ClipHistoryService : IDisposable
{
    private const int WM_CLIPBOARDUPDATE = 0x031D;
    private const int MaxTextChars = 1_000_000;
    private const int MaxFormattedChars = 600_000;
    private const long MaxImagePixels = 60_000_000;

    [DllImport("user32.dll", SetLastError = true)] private static extern bool AddClipboardFormatListener(IntPtr hwnd);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool RemoveClipboardFormatListener(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr GetClipboardOwner();

    public static string Folder => Path.Combine(AppPaths.LocalDir, "clipboard");
    private static string IndexFile => Path.Combine(Folder, "history.json");

    private readonly ClipboardSettings _settings;
    private readonly Debouncer _saver;
    private readonly DispatcherTimer _readTimer;
    private HwndSource? _source;
    private bool _listening;
    private int _readAttempts;
    private readonly Dictionary<uint, string> _appNames = new();

    public ObservableCollection<ClipItem> Items { get; } = [];
    public event EventHandler? Changed;

    public ClipHistoryService(ClipboardSettings settings)
    {
        _settings = settings;
        _saver = new Debouncer(TimeSpan.FromSeconds(1), SaveNow);
        _readTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        _readTimer.Tick += (_, _) => { _readTimer.Stop(); ReadClipboard(); };
        Load();
        Items.CollectionChanged += (_, _) => Changed?.Invoke(this, EventArgs.Empty);
        settings.PropertyChanged += (_, e) =>
        {
            switch (e.PropertyName)
            {
                case nameof(ClipboardSettings.Enabled): Apply(); break;
                case nameof(ClipboardSettings.MaxItems): Prune(); Save(); break;
                case nameof(ClipboardSettings.KeepAfterRestart): Save(); break;
            }
        };
    }

    // ---------- Écoute ----------
    public bool IsListening => _listening;

    public void Apply()
    {
        if (_settings.Enabled) Start(); else Stop();
    }

    private void Start()
    {
        if (_listening) return;
        if (_source is null)
        {
            var p = new HwndSourceParameters("ToolHubClipboard") { ParentWindow = Native.HWND_MESSAGE, WindowStyle = 0 };
            _source = new HwndSource(p);
            _source.AddHook(WndProc);
        }
        _listening = AddClipboardFormatListener(_source.Handle);
        if (!_listening) Log.Warn($"Historique du presse-papiers : écoute impossible ({Marshal.GetLastWin32Error()})");
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void Stop()
    {
        if (_listening && _source is not null) RemoveClipboardFormatListener(_source.Handle);
        _listening = false;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_CLIPBOARDUPDATE)
        {
            // Une copie déclenche souvent plusieurs notifications : on attend que ça se calme.
            _readAttempts = 0;
            _readTimer.Stop();
            _readTimer.Start();
            handled = true;
        }
        return IntPtr.Zero;
    }

    private void ReadClipboard()
    {
        IDataObject? data;
        try { data = Clipboard.GetDataObject(); }
        catch (Exception ex) when (ex is COMException or ExternalException)
        {
            // Presse-papiers encore ouvert par l'autre application : on réessaie un peu plus tard.
            if (++_readAttempts <= 5) { _readTimer.Interval = TimeSpan.FromMilliseconds(100 * _readAttempts); _readTimer.Start(); }
            return;
        }
        finally { _readTimer.Interval = TimeSpan.FromMilliseconds(120); }
        if (data is null) return;
        try
        {
            if (IsExcluded(data)) return;
            var snap = Snapshot(data, SourceName());
            if (snap is not null) Ingest(snap);
        }
        catch (Exception ex) { Log.Error("Historique du presse-papiers : lecture", ex); }
    }

    /// <summary>Copies marquées « à ne pas conserver » (gestionnaires de mots de passe, applis qui le demandent).</summary>
    public static bool IsExcluded(IDataObject d)
    {
        if (d.GetDataPresent("ExcludeClipboardContentFromMonitorProcessing") || d.GetDataPresent("Clipboard Viewer Ignore")) return true;
        if (d.GetDataPresent("CanIncludeInClipboardHistory"))
        {
            try
            {
                if (d.GetData("CanIncludeInClipboardHistory") is MemoryStream ms && ms.Length >= 4)
                {
                    var b = ms.ToArray();
                    if (BitConverter.ToInt32(b, 0) == 0) return true;
                }
            }
            catch { }
        }
        return false;
    }

    private static ClipSnapshot? Snapshot(IDataObject d, string source)
    {
        if (d.GetDataPresent(DataFormats.FileDrop) && d.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
            return new ClipSnapshot(ClipKind.Files, Files: files, Source: source);

        if (d.GetDataPresent(DataFormats.UnicodeText) && d.GetData(DataFormats.UnicodeText) is string text && text.Length > 0)
        {
            string? html = null, rtf = null;
            try { if (d.GetDataPresent(DataFormats.Html)) html = d.GetData(DataFormats.Html) as string; } catch { }
            try { if (d.GetDataPresent(DataFormats.Rtf)) rtf = d.GetData(DataFormats.Rtf) as string; } catch { }
            return new ClipSnapshot(ClipKind.Text, text, html, rtf, Source: source);
        }

        if (App.Settings.Clipboard.KeepImages)
        {
            BitmapSource? img = null;
            try
            {
                if (d.GetDataPresent("PNG") && d.GetData("PNG") is MemoryStream png)
                    img = BitmapFrame.Create(png, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            }
            catch { }
            if (img is null && d.GetDataPresent(DataFormats.Bitmap))
            {
                try { img = Clipboard.GetImage(); } catch { }
            }
            if (img is not null) return new ClipSnapshot(ClipKind.Image, Image: img, Source: source);
        }
        return null;
    }

    private string SourceName()
    {
        try
        {
            var owner = GetClipboardOwner();
            if (owner == IntPtr.Zero) return "";
            Native.GetWindowThreadProcessId(owner, out uint pid);
            if (pid == Environment.ProcessId) return "ToolHub";
            if (_appNames.TryGetValue(pid, out var n)) return n;
            using var p = Process.GetProcessById((int)pid);
            string name = p.ProcessName;
            try { var desc = p.MainModule?.FileVersionInfo.FileDescription; if (!string.IsNullOrWhiteSpace(desc) && desc.Length <= 40) name = desc.Trim(); } catch { }
            if (_appNames.Count > 200) _appNames.Clear();
            _appNames[pid] = name;
            return name;
        }
        catch { return ""; }
    }

    // ---------- Historique ----------
    /// <summary>Ajoute (ou remonte en tête) un contenu copié. Retourne l'élément, ou null s'il est ignoré.</summary>
    public ClipItem? Ingest(ClipSnapshot s)
    {
        string hash;
        byte[]? pngBytes = null;
        int w = 0, h = 0;
        switch (s.Kind)
        {
            case ClipKind.Text:
                if (s.Text.Length > MaxTextChars || string.IsNullOrWhiteSpace(s.Text)) return null;
                hash = "T" + Sha(Encoding.UTF8.GetBytes(s.Text));
                break;
            case ClipKind.Files:
                if (s.Files is not { Length: > 0 }) return null;
                hash = "F" + Sha(Encoding.UTF8.GetBytes(string.Join('\n', s.Files)));
                break;
            default:
                if (s.Image is null) return null;
                w = s.Image.PixelWidth; h = s.Image.PixelHeight;
                if (w <= 0 || h <= 0 || (long)w * h > MaxImagePixels) return null;
                var bgra = s.Image.Format == PixelFormats.Bgra32 ? s.Image : new FormatConvertedBitmap(s.Image, PixelFormats.Bgra32, null, 0);
                var pixels = new byte[w * h * 4];
                bgra.CopyPixels(pixels, w * 4, 0);
                hash = "I" + Sha(pixels);
                if (Items.Any(i => i.Hash == hash)) break;
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(bgra));
                using (var ms = new MemoryStream()) { enc.Save(ms); pngBytes = ms.ToArray(); }
                break;
        }

        var existing = Items.FirstOrDefault(i => i.Hash == hash);
        if (existing is not null)
        {
            existing.Time = DateTime.Now;
            if (s.Kind == ClipKind.Text && (s.Html is not null || s.Rtf is not null))
            {
                existing.Html = Limit(s.Html); existing.Rtf = Limit(s.Rtf);
            }
            if (s.Source.Length > 0 && s.Source != "ToolHub") existing.Source = s.Source;
            int idx = Items.IndexOf(existing);
            if (idx > 0) Items.Move(idx, 0);
            existing.Touch();
            Save();
            return existing;
        }

        var item = new ClipItem { Kind = s.Kind, Hash = hash, Source = s.Source == "ToolHub" ? "" : s.Source };
        switch (s.Kind)
        {
            case ClipKind.Text:
                item.Text = s.Text; item.Html = Limit(s.Html); item.Rtf = Limit(s.Rtf);
                break;
            case ClipKind.Files:
                item.Text = string.Join('\n', s.Files!);
                break;
            case ClipKind.Image:
                Directory.CreateDirectory(Folder);
                item.ImageFile = item.Id + ".png";
                item.ImageWidth = w; item.ImageHeight = h;
                File.WriteAllBytes(item.ImagePath, pngBytes!);
                break;
        }
        Items.Insert(0, item);
        Prune();
        Save();
        return item;
    }

    private static string? Limit(string? s) => s is null || s.Length > MaxFormattedChars ? null : s;

    private static string Sha(byte[] data) => Convert.ToHexString(SHA256.HashData(data))[..32];

    private void Prune()
    {
        int max = Math.Clamp(_settings.MaxItems, 5, 2000);
        var loose = Items.Where(i => !i.Pinned).ToList();
        for (int i = max; i < loose.Count; i++) RemoveCore(loose[i]);
    }

    public void Remove(ClipItem item) { RemoveCore(item); Save(); }

    private void RemoveCore(ClipItem item)
    {
        Items.Remove(item);
        if (item.ImageFile is not null) try { File.Delete(item.ImagePath); } catch { }
    }

    public void TogglePin(ClipItem item) { item.Pinned = !item.Pinned; Prune(); Save(); }

    /// <summary>Vide l'historique en gardant les éléments épinglés.</summary>
    public void ClearUnpinned()
    {
        foreach (var i in Items.Where(i => !i.Pinned).ToList()) RemoveCore(i);
        Save();
    }

    public void TouchAll() { foreach (var i in Items) i.Touch(); }

    // ---------- Coller ----------
    /// <summary>Remet un élément dans le presse-papiers. <paramref name="plain"/> : texte seul, sans mise en forme.</summary>
    public bool SetClipboard(ClipItem item, bool plain)
    {
        var data = new DataObject();
        switch (item.Kind)
        {
            case ClipKind.Text:
                data.SetData(DataFormats.UnicodeText, item.Text);
                if (!plain)
                {
                    if (item.Html is not null) data.SetData(DataFormats.Html, item.Html);
                    if (item.Rtf is not null) data.SetData(DataFormats.Rtf, item.Rtf);
                }
                break;
            case ClipKind.Files:
                if (plain) data.SetData(DataFormats.UnicodeText, string.Join(Environment.NewLine, item.Paths));
                else
                {
                    var sc = new StringCollection();
                    sc.AddRange(item.Paths);
                    data.SetFileDropList(sc);
                }
                break;
            case ClipKind.Image:
                if (!File.Exists(item.ImagePath)) return false;
                var bytes = File.ReadAllBytes(item.ImagePath);
                var frame = BitmapFrame.Create(new MemoryStream(bytes), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                data.SetImage(frame);
                data.SetData("PNG", new MemoryStream(bytes));
                break;
        }
        return SetDataObject(data);
    }

    private static bool SetDataObject(DataObject data)
    {
        for (int i = 0; i < 6; i++)
        {
            try { Clipboard.SetDataObject(data, true); return true; }
            catch (Exception ex) when (ex is COMException or ExternalException) { Thread.Sleep(40 + i * 30); }
        }
        return false;
    }

    /// <summary>Met l'élément dans le presse-papiers puis le colle dans la fenêtre <paramref name="target"/>.</summary>
    public void Paste(ClipItem item, bool plain, IntPtr target)
    {
        if (!SetClipboard(item, plain))
        {
            App.Tray.Notify("Presse-papiers occupé", "Une autre application le bloque : réessayez.", warning: true);
            return;
        }
        App.Stats.Add(StatKeys.ClipboardPastes);
        SendPaste(target);
    }

    /// <summary>Colle le contenu actuel du presse-papiers en texte brut (sans mise en forme).</summary>
    public void PastePlainCurrent()
    {
        string? text = null;
        try { if (Clipboard.ContainsText()) text = Clipboard.GetText(); } catch { }
        if (string.IsNullOrEmpty(text))
        {
            App.Tray.Notify("Rien à coller", "Le presse-papiers ne contient pas de texte.");
            return;
        }
        var data = new DataObject();
        data.SetData(DataFormats.UnicodeText, text);
        if (!SetDataObject(data)) return;
        App.Stats.Add(StatKeys.ClipboardPastes);
        SendPaste(Native.GetForegroundWindow());
    }

    private static void SendPaste(IntPtr target)
    {
        if (target == IntPtr.Zero) return;
        Native.SetForegroundWindow(target);
        var dispatcher = Application.Current.Dispatcher;
        Task.Run(async () =>
        {
            // On attend que l'utilisateur ait relâché les touches du raccourci (sinon Ctrl+Alt+V au lieu de Ctrl+V).
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 2500 && ModifiersDown()) await Task.Delay(15);
            await Task.Delay(60);
            var game = App.Guard.BlockingGame();
            if (game is not null)
            {
                _ = dispatcher.BeginInvoke(() => App.Tray.Notify("Copié dans le presse-papiers", $"Collage automatique désactivé dans {game} (anti-cheat) : faites Ctrl+V.", warning: true));
                return;
            }
            if (Native.GetForegroundWindow() != target)
            {
                Native.SetForegroundWindow(target);
                await Task.Delay(60);
                if (Native.GetForegroundWindow() != target)
                {
                    _ = dispatcher.BeginInvoke(() => App.Tray.Notify("Copié dans le presse-papiers", "Faites Ctrl+V pour coller."));
                    return;
                }
            }
            InputSimulator.Tap(new Hotkey(ModifierKeys.Control, Key.V));
        });
    }

    private static bool ModifiersDown()
    {
        foreach (int vk in new[] { 0x10, 0x11, 0x12, 0x5B, 0x5C })
            if ((Native.GetAsyncKeyState(vk) & 0x8000) != 0) return true;
        return false;
    }

    public void ShowPopup() => ClipPopup.Toggle(this);

    // ---------- Sauvegarde ----------
    private static readonly JsonSerializerOptions JsonOpts = new(JsonStore.Options) { WriteIndented = false };

    private void Load()
    {
        try
        {
            if (File.Exists(IndexFile))
            {
                var lib = JsonSerializer.Deserialize<ClipLibrary>(File.ReadAllText(IndexFile), JsonOpts);
                foreach (var i in lib?.Items ?? [])
                {
                    if (!_settings.KeepAfterRestart && !i.Pinned) continue;
                    if (i.Kind == ClipKind.Image && !File.Exists(i.ImagePath)) continue;
                    Items.Add(i);
                }
            }
        }
        catch (Exception ex) { Log.Error("Historique du presse-papiers : lecture du fichier", ex); }
        CleanOrphanImages();
    }

    private void CleanOrphanImages()
    {
        try
        {
            if (!Directory.Exists(Folder)) return;
            var used = Items.Where(i => i.ImageFile is not null).Select(i => i.ImageFile!).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var f in Directory.EnumerateFiles(Folder, "*.png"))
                if (!used.Contains(Path.GetFileName(f))) try { File.Delete(f); } catch { }
        }
        catch { }
    }

    private void Save() => _saver.Trigger();

    public void SaveNow()
    {
        try
        {
            List<ClipItem> items = [];
            Application.Current?.Dispatcher.Invoke(() => items = Items.Where(i => _settings.KeepAfterRestart || i.Pinned).ToList());
            Directory.CreateDirectory(Folder);
            var tmp = IndexFile + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(new ClipLibrary { Items = items }, JsonOpts));
            File.Move(tmp, IndexFile, true);
        }
        catch (Exception ex) { Log.Error("Historique du presse-papiers : écriture", ex); }
    }

    public void Dispose()
    {
        Stop();
        _saver.Flush();
        _saver.Dispose();
        if (!_settings.KeepAfterRestart)
        {
            // Les images non épinglées ne doivent pas rester sur le disque.
            foreach (var i in Items.Where(i => !i.Pinned && i.ImageFile is not null))
                try { File.Delete(i.ImagePath); } catch { }
        }
        _source?.Dispose();
    }
}
