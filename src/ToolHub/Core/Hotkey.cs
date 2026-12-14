using System.Text.Json.Serialization;
using System.Windows.Input;

namespace ToolHub.Core;

/// <summary>Combinaison de touches (modificateurs + touche). Sert aux raccourcis globaux et aux étapes de macro.</summary>
public sealed class Hotkey : IEquatable<Hotkey>
{
    public ModifierKeys Modifiers { get; set; }
    public Key Key { get; set; }

    public Hotkey() { }
    public Hotkey(ModifierKeys modifiers, Key key) { Modifiers = modifiers; Key = key; }

    [JsonIgnore] public bool IsEmpty => Key == Key.None;
    [JsonIgnore] public uint VirtualKey => (uint)KeyInterop.VirtualKeyFromKey(Key);

    [JsonIgnore]
    public uint NativeModifiers
    {
        get
        {
            uint m = 0;
            if (Modifiers.HasFlag(ModifierKeys.Alt)) m |= Native.MOD_ALT;
            if (Modifiers.HasFlag(ModifierKeys.Control)) m |= Native.MOD_CONTROL;
            if (Modifiers.HasFlag(ModifierKeys.Shift)) m |= Native.MOD_SHIFT;
            if (Modifiers.HasFlag(ModifierKeys.Windows)) m |= Native.MOD_WIN;
            return m;
        }
    }

    public Hotkey Clone() => new(Modifiers, Key);

    public override string ToString()
    {
        if (IsEmpty) return "Aucun";
        var parts = new List<string>();
        if (Modifiers.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
        if (Modifiers.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
        if (Modifiers.HasFlag(ModifierKeys.Shift)) parts.Add("Maj");
        if (Modifiers.HasFlag(ModifierKeys.Windows)) parts.Add("Win");
        parts.Add(KeyName(Key));
        return string.Join(" + ", parts);
    }

    public static string KeyName(Key key) => key switch
    {
        Key.Snapshot => "Impr. écran",
        Key.Space => "Espace",
        Key.Return => "Entrée",
        Key.Escape => "Échap",
        Key.Back => "Retour arrière",
        Key.Delete => "Suppr",
        Key.Insert => "Inser",
        Key.Home => "Début",
        Key.End => "Fin",
        Key.PageUp => "Page préc.",
        Key.PageDown => "Page suiv.",
        Key.Left => "←",
        Key.Right => "→",
        Key.Up => "↑",
        Key.Down => "↓",
        Key.Tab => "Tab",
        Key.Pause => "Pause",
        Key.Scroll => "Arrêt défil",
        Key.CapsLock => "Verr. maj",
        >= Key.D0 and <= Key.D9 => ((int)(key - Key.D0)).ToString(),
        >= Key.NumPad0 and <= Key.NumPad9 => "Pavé " + (int)(key - Key.NumPad0),
        Key.Multiply => "Pavé *",
        Key.Add => "Pavé +",
        Key.Subtract => "Pavé -",
        Key.Divide => "Pavé /",
        Key.Decimal => "Pavé .",
        Key.LeftCtrl or Key.RightCtrl => "Ctrl",
        Key.LeftShift or Key.RightShift => "Maj",
        Key.LeftAlt or Key.RightAlt => "Alt",
        Key.LWin or Key.RWin => "Win",
        _ => key.ToString(),
    };

    public static bool IsModifierKey(Key k) => k is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
        or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin or Key.System;

    public bool Equals(Hotkey? other) => other is not null && other.Modifiers == Modifiers && other.Key == Key;
    public override bool Equals(object? obj) => Equals(obj as Hotkey);
    public override int GetHashCode() => HashCode.Combine(Modifiers, Key);
}
