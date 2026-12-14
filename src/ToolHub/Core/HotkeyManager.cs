using System.Windows.Interop;

namespace ToolHub.Core;

/// <summary>
/// Raccourcis globaux via RegisterHotKey : l'API standard de Windows, sans hook clavier.
/// Elle ne lit pas les frappes des autres applications, ce qui la rend compatible avec les anti-cheats.
/// </summary>
public sealed class HotkeyManager : IDisposable
{
    private sealed class Entry
    {
        public required string Name;
        public required Hotkey Hotkey;
        public required Action Callback;
        public int Id;
        public bool Registered;
    }

    private readonly HwndSource _source;
    private readonly Dictionary<string, Entry> _entries = new();
    private readonly Dictionary<int, Entry> _byId = new();
    private int _nextId = 1;
    private int _suspendCount;

    public event EventHandler? Changed;

    public HotkeyManager()
    {
        var p = new HwndSourceParameters("ToolHubHotkeys") { ParentWindow = Native.HWND_MESSAGE, WindowStyle = 0 };
        _source = new HwndSource(p);
        _source.AddHook(WndProc);
    }

    /// <summary>Associe (ou remplace) un raccourci nommé. Retourne false si Windows refuse (déjà pris par une autre appli).</summary>
    public bool Set(string name, Hotkey? hotkey, Action callback)
    {
        Remove(name, raise: false);
        if (hotkey is null || hotkey.IsEmpty) { Changed?.Invoke(this, EventArgs.Empty); return true; }
        var e = new Entry { Name = name, Hotkey = hotkey.Clone(), Callback = callback, Id = _nextId++ };
        _entries[name] = e;
        _byId[e.Id] = e;
        if (_suspendCount == 0) RegisterEntry(e);
        Changed?.Invoke(this, EventArgs.Empty);
        return e.Registered || _suspendCount > 0;
    }

    public void Remove(string name) => Remove(name, raise: true);

    private void Remove(string name, bool raise)
    {
        if (!_entries.Remove(name, out var e)) return;
        _byId.Remove(e.Id);
        if (e.Registered) Native.UnregisterHotKey(_source.Handle, e.Id);
        if (raise) Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Raccourci en conflit avec une autre application ?</summary>
    public bool IsFailed(string name) => _suspendCount == 0 && _entries.TryGetValue(name, out var e) && !e.Registered;

    public IEnumerable<string> FailedNames => _entries.Values.Where(e => !e.Registered && _suspendCount == 0).Select(e => e.Name);

    /// <summary>Trouve un autre raccourci de ToolHub qui utilise déjà la même combinaison.</summary>
    public string? FindDuplicate(string name, Hotkey hotkey)
        => _entries.Values.FirstOrDefault(e => e.Name != name && e.Hotkey.Equals(hotkey))?.Name;

    /// <summary>Désactive temporairement tous les raccourcis (pendant la saisie d'un nouveau raccourci).</summary>
    public void Suspend()
    {
        if (_suspendCount++ > 0) return;
        foreach (var e in _entries.Values)
            if (e.Registered) { Native.UnregisterHotKey(_source.Handle, e.Id); e.Registered = false; }
    }

    public void Resume()
    {
        if (_suspendCount == 0 || --_suspendCount > 0) return;
        foreach (var e in _entries.Values) RegisterEntry(e);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void RegisterEntry(Entry e)
    {
        e.Registered = Native.RegisterHotKey(_source.Handle, e.Id, e.Hotkey.NativeModifiers | Native.MOD_NOREPEAT, e.Hotkey.VirtualKey);
        if (!e.Registered) Log.Warn($"Raccourci « {e.Name} » ({e.Hotkey}) refusé par Windows : déjà utilisé.");
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Native.WM_HOTKEY && _byId.TryGetValue(wParam.ToInt32(), out var e))
        {
            handled = true;
            try { e.Callback(); }
            catch (Exception ex) { Log.Error($"Raccourci {e.Name}", ex); }
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        foreach (var e in _entries.Values)
            if (e.Registered) Native.UnregisterHotKey(_source.Handle, e.Id);
        _entries.Clear();
        _source.Dispose();
    }
}
