using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Input;
using ToolHub.Core;

namespace ToolHub.Features.Macros;

/// <summary>
/// Enregistre clavier et clics souris pour créer une macro. Les hooks bas niveau ne sont installés
/// que pendant l'enregistrement, et retirés dès qu'il s'arrête.
/// </summary>
public sealed class MacroRecorder : IDisposable
{
    private enum Kind { KeyDown, KeyUp, MouseDown, MouseUp, Wheel }
    private sealed record Ev(Kind Kind, long Ms, Key Key, MouseButtonKind Button, int X, int Y, int Wheel);

    private readonly List<Ev> _events = [];
    private readonly HashSet<Key> _down = [];
    private readonly Stopwatch _clock = new();
    private readonly Native.HookProc _kbProc, _mouseProc;
    private IntPtr _kbHook, _mouseHook;

    /// <summary>Zone à ignorer (le panneau « Arrêter » de l'enregistrement), en pixels physiques.</summary>
    public Func<System.Drawing.Rectangle>? IgnoreArea { get; set; }

    public MacroRecorder()
    {
        _kbProc = KeyboardProc;
        _mouseProc = MouseProc;
    }

    public void Start()
    {
        _events.Clear();
        _down.Clear();
        var mod = Native.GetModuleHandle(null);
        _kbHook = Native.SetWindowsHookEx(Native.WH_KEYBOARD_LL, _kbProc, mod, 0);
        _mouseHook = Native.SetWindowsHookEx(Native.WH_MOUSE_LL, _mouseProc, mod, 0);
        _clock.Restart();
    }

    public List<MacroStep> Stop()
    {
        Dispose();
        return BuildSteps();
    }

    public void Dispose()
    {
        if (_kbHook != IntPtr.Zero) { Native.UnhookWindowsHookEx(_kbHook); _kbHook = IntPtr.Zero; }
        if (_mouseHook != IntPtr.Zero) { Native.UnhookWindowsHookEx(_mouseHook); _mouseHook = IntPtr.Zero; }
        _clock.Stop();
    }

    private IntPtr KeyboardProc(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            var k = Marshal.PtrToStructure<Native.KBDLLHOOKSTRUCT>(lParam);
            if ((k.flags & Native.LLKHF_INJECTED) == 0)
            {
                int msg = wParam.ToInt32();
                var key = KeyInterop.KeyFromVirtualKey((int)k.vkCode);
                if (msg is Native.WM_KEYDOWN or Native.WM_SYSKEYDOWN)
                {
                    if (_down.Add(key)) _events.Add(new Ev(Kind.KeyDown, _clock.ElapsedMilliseconds, key, default, 0, 0, 0));
                }
                else if (msg is Native.WM_KEYUP or Native.WM_SYSKEYUP)
                {
                    _down.Remove(key);
                    _events.Add(new Ev(Kind.KeyUp, _clock.ElapsedMilliseconds, key, default, 0, 0, 0));
                }
            }
        }
        return Native.CallNextHookEx(_kbHook, nCode, wParam, lParam);
    }

    private IntPtr MouseProc(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            var m = Marshal.PtrToStructure<Native.MSLLHOOKSTRUCT>(lParam);
            if ((m.flags & Native.LLMHF_INJECTED) == 0 && !(IgnoreArea?.Invoke().Contains(m.pt.X, m.pt.Y) ?? false))
            {
                long t = _clock.ElapsedMilliseconds;
                switch (wParam.ToInt32())
                {
                    case Native.WM_LBUTTONDOWN: _events.Add(new Ev(Kind.MouseDown, t, Key.None, MouseButtonKind.Gauche, m.pt.X, m.pt.Y, 0)); break;
                    case Native.WM_LBUTTONUP: _events.Add(new Ev(Kind.MouseUp, t, Key.None, MouseButtonKind.Gauche, m.pt.X, m.pt.Y, 0)); break;
                    case Native.WM_RBUTTONDOWN: _events.Add(new Ev(Kind.MouseDown, t, Key.None, MouseButtonKind.Droit, m.pt.X, m.pt.Y, 0)); break;
                    case Native.WM_RBUTTONUP: _events.Add(new Ev(Kind.MouseUp, t, Key.None, MouseButtonKind.Droit, m.pt.X, m.pt.Y, 0)); break;
                    case Native.WM_MBUTTONDOWN: _events.Add(new Ev(Kind.MouseDown, t, Key.None, MouseButtonKind.Milieu, m.pt.X, m.pt.Y, 0)); break;
                    case Native.WM_MBUTTONUP: _events.Add(new Ev(Kind.MouseUp, t, Key.None, MouseButtonKind.Milieu, m.pt.X, m.pt.Y, 0)); break;
                    case Native.WM_MOUSEWHEEL:
                        short delta = (short)((m.mouseData >> 16) & 0xFFFF);
                        _events.Add(new Ev(Kind.Wheel, t, Key.None, default, m.pt.X, m.pt.Y, delta / 120));
                        break;
                }
            }
        }
        return Native.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
    }

    /// <summary>Transforme les événements bruts en étapes lisibles (appui + relâchement = « Appuyer sur »).</summary>
    private List<MacroStep> BuildSteps()
    {
        var steps = new List<MacroStep>();
        long last = 0;
        bool first = true;
        for (int i = 0; i < _events.Count; i++)
        {
            var e = _events[i];
            long gap = e.Ms - last;
            if (!first && gap >= 15) steps.Add(new MacroStep { Type = MacroStepType.Attendre, DelayMs = (int)gap });
            first = false;
            last = e.Ms;

            var next = i + 1 < _events.Count ? _events[i + 1] : null;
            switch (e.Kind)
            {
                case Kind.KeyDown when next is { Kind: Kind.KeyUp } && next.Key == e.Key && !Hotkey.IsModifierKey(e.Key):
                    steps.Add(new MacroStep { Type = MacroStepType.Touche, Combo = new Hotkey(ModifierKeys.None, e.Key) });
                    last = next.Ms; i++;
                    break;
                case Kind.KeyDown:
                    steps.Add(new MacroStep { Type = MacroStepType.ToucheEnfoncee, Combo = new Hotkey(ModifierKeys.None, e.Key) });
                    break;
                case Kind.KeyUp:
                    steps.Add(new MacroStep { Type = MacroStepType.ToucheRelachee, Combo = new Hotkey(ModifierKeys.None, e.Key) });
                    break;
                case Kind.MouseDown when next is { Kind: Kind.MouseUp } && next.Button == e.Button && Math.Abs(next.X - e.X) < 5 && Math.Abs(next.Y - e.Y) < 5:
                    steps.Add(new MacroStep { Type = MacroStepType.Clic, Button = e.Button, UseCurrentPosition = false, X = e.X, Y = e.Y });
                    last = next.Ms; i++;
                    break;
                case Kind.MouseDown:
                    steps.Add(new MacroStep { Type = MacroStepType.BoutonEnfonce, Button = e.Button, UseCurrentPosition = false, X = e.X, Y = e.Y });
                    break;
                case Kind.MouseUp:
                    steps.Add(new MacroStep { Type = MacroStepType.Deplacer, X = e.X, Y = e.Y });
                    steps.Add(new MacroStep { Type = MacroStepType.BoutonRelache, Button = e.Button });
                    break;
                case Kind.Wheel:
                    steps.Add(new MacroStep { Type = MacroStepType.Molette, Amount = e.Wheel });
                    break;
            }
        }
        return steps;
    }
}
