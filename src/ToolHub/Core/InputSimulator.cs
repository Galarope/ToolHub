using System.Runtime.InteropServices;
using System.Windows.Input;

namespace ToolHub.Core;

/// <summary>Simulation clavier/souris via SendInput (API utilisateur standard, sans pilote).</summary>
public static class InputSimulator
{
    private static readonly int InputSize = Marshal.SizeOf<Native.INPUT>();

    private static void Send(params Native.INPUT[] inputs) => Native.SendInput((uint)inputs.Length, inputs, InputSize);

    private static Native.INPUT Mouse(uint flags, uint data = 0, int dx = 0, int dy = 0) => new()
    {
        type = Native.INPUT_MOUSE,
        U = new Native.InputUnion { mi = new Native.MOUSEINPUT { dwFlags = flags, mouseData = data, dx = dx, dy = dy } },
    };

    private static (uint down, uint up) Flags(MouseButtonKind b) => b switch
    {
        MouseButtonKind.Droit => (Native.MOUSEEVENTF_RIGHTDOWN, Native.MOUSEEVENTF_RIGHTUP),
        MouseButtonKind.Milieu => (Native.MOUSEEVENTF_MIDDLEDOWN, Native.MOUSEEVENTF_MIDDLEUP),
        _ => (Native.MOUSEEVENTF_LEFTDOWN, Native.MOUSEEVENTF_LEFTUP),
    };

    public static void Click(MouseButtonKind button)
    {
        var (down, up) = Flags(button);
        Send(Mouse(down), Mouse(up));
    }

    public static void MouseDown(MouseButtonKind button) => Send(Mouse(Flags(button).down));
    public static void MouseUp(MouseButtonKind button) => Send(Mouse(Flags(button).up));

    public static void MoveTo(int x, int y) => Native.SetCursorPos(x, y);

    public static void Scroll(int notches) => Send(Mouse(Native.MOUSEEVENTF_WHEEL, unchecked((uint)(notches * 120))));

    private static bool IsExtended(ushort vk) => vk is 0x21 or 0x22 or 0x23 or 0x24 or 0x25 or 0x26 or 0x27 or 0x28
        or 0x2D or 0x2E or 0x5B or 0x5C or 0x6F or 0x90 or 0xA3 or 0xA5 or 0x2C;

    private static Native.INPUT Key(ushort vk, bool up)
    {
        uint flags = up ? Native.KEYEVENTF_KEYUP : 0;
        if (IsExtended(vk)) flags |= Native.KEYEVENTF_EXTENDEDKEY;
        return new Native.INPUT
        {
            type = Native.INPUT_KEYBOARD,
            U = new Native.InputUnion { ki = new Native.KEYBDINPUT { wVk = vk, wScan = (ushort)Native.MapVirtualKey(vk, 0), dwFlags = flags } },
        };
    }

    public static void KeyDown(Key key) => Send(Key((ushort)KeyInterop.VirtualKeyFromKey(key), false));
    public static void KeyUp(Key key) => Send(Key((ushort)KeyInterop.VirtualKeyFromKey(key), true));

    /// <summary>Appuie sur une combinaison (ex. Ctrl+C) : modificateurs enfoncés, touche, puis relâchement.</summary>
    public static void Tap(Hotkey combo)
    {
        var list = new List<Native.INPUT>();
        var mods = ModifierVks(combo.Modifiers).ToList();
        foreach (var m in mods) list.Add(Key(m, false));
        if (!combo.IsEmpty)
        {
            ushort vk = (ushort)combo.VirtualKey;
            list.Add(Key(vk, false));
            list.Add(Key(vk, true));
        }
        for (int i = mods.Count - 1; i >= 0; i--) list.Add(Key(mods[i], true));
        Send([.. list]);
    }

    public static void ComboDown(Hotkey combo)
    {
        foreach (var m in ModifierVks(combo.Modifiers)) Send(Key(m, false));
        if (!combo.IsEmpty) Send(Key((ushort)combo.VirtualKey, false));
    }

    public static void ComboUp(Hotkey combo)
    {
        if (!combo.IsEmpty) Send(Key((ushort)combo.VirtualKey, true));
        foreach (var m in ModifierVks(combo.Modifiers).Reverse()) Send(Key(m, true));
    }

    private static IEnumerable<ushort> ModifierVks(ModifierKeys m)
    {
        if (m.HasFlag(ModifierKeys.Control)) yield return 0x11;
        if (m.HasFlag(ModifierKeys.Alt)) yield return 0x12;
        if (m.HasFlag(ModifierKeys.Shift)) yield return 0x10;
        if (m.HasFlag(ModifierKeys.Windows)) yield return 0x5B;
    }

    /// <summary>Tape un texte caractère par caractère (Unicode, indépendant de la disposition du clavier).</summary>
    public static void TypeText(string text, int delayMs, CancellationToken ct)
    {
        foreach (char c in text.Replace("\r\n", "\n"))
        {
            ct.ThrowIfCancellationRequested();
            if (c == '\n')
            {
                Send(Key(0x0D, false), Key(0x0D, true));
            }
            else
            {
                Send(
                    new Native.INPUT { type = Native.INPUT_KEYBOARD, U = new Native.InputUnion { ki = new Native.KEYBDINPUT { wScan = c, dwFlags = Native.KEYEVENTF_UNICODE } } },
                    new Native.INPUT { type = Native.INPUT_KEYBOARD, U = new Native.InputUnion { ki = new Native.KEYBDINPUT { wScan = c, dwFlags = Native.KEYEVENTF_UNICODE | Native.KEYEVENTF_KEYUP } } });
            }
            if (delayMs > 0) PreciseDelay.Wait(delayMs, ct);
        }
    }

    public static bool IsKeyDown(Hotkey key) => !key.IsEmpty && (Native.GetAsyncKeyState((int)key.VirtualKey) & 0x8000) != 0;
}

/// <summary>Attente précise à la milliseconde (Sleep + attente active sur la fin).</summary>
public static class PreciseDelay
{
    public static void Wait(double ms, CancellationToken ct)
    {
        if (ms <= 0) return;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            double remaining = ms - sw.Elapsed.TotalMilliseconds;
            if (remaining <= 0) return;
            if (remaining > 20) ct.WaitHandle.WaitOne(TimeSpan.FromMilliseconds(Math.Min(remaining - 2, 200)));
            else if (remaining > 2) Thread.Sleep(1);
            else Thread.SpinWait(50);
        }
    }
}
