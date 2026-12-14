using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ToolHub.Core;

namespace ToolHub.Controls;

/// <summary>Champ qui enregistre une combinaison de touches. Retour arrière ou Suppr pour l'effacer, Échap pour annuler.</summary>
public sealed class HotkeyBox : TextBox
{
    public static readonly DependencyProperty HotkeyProperty = DependencyProperty.Register(
        nameof(Hotkey), typeof(Hotkey), typeof(HotkeyBox),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, _) => ((HotkeyBox)d).Refresh()));

    public static readonly DependencyProperty HotkeyIdProperty = DependencyProperty.Register(
        nameof(HotkeyId), typeof(string), typeof(HotkeyBox), new PropertyMetadata(null, (d, _) => ((HotkeyBox)d).Refresh()));

    /// <summary>Si vrai, ne suspend pas les raccourcis globaux (utile pour les étapes de macro).</summary>
    public static readonly DependencyProperty IsMacroKeyProperty = DependencyProperty.Register(
        nameof(IsMacroKey), typeof(bool), typeof(HotkeyBox), new PropertyMetadata(false));

    public Hotkey? Hotkey { get => (Hotkey?)GetValue(HotkeyProperty); set => SetValue(HotkeyProperty, value); }
    public string? HotkeyId { get => (string?)GetValue(HotkeyIdProperty); set => SetValue(HotkeyIdProperty, value); }
    public bool IsMacroKey { get => (bool)GetValue(IsMacroKeyProperty); set => SetValue(IsMacroKeyProperty, value); }

    private bool _capturing;
    private Brush? _defaultBorder;

    public HotkeyBox()
    {
        IsReadOnly = true;
        IsReadOnlyCaretVisible = false;
        IsUndoEnabled = false;
        Cursor = Cursors.Hand;
        MinWidth = 150;
        ContextMenu = null;
        ToolTip = "Cliquez puis appuyez sur la combinaison voulue.\nRetour arrière : supprimer • Échap : annuler";
        Loaded += (_, _) =>
        {
            if (Style is null && TryFindResource(typeof(TextBox)) is Style s) Style = s;
            _defaultBorder ??= BorderBrush;
            App.Hotkeys.Changed += OnHotkeysChanged;
            Refresh();
        };
        Unloaded += (_, _) => App.Hotkeys.Changed -= OnHotkeysChanged;
    }

    private void OnHotkeysChanged(object? s, EventArgs e) => Dispatcher.BeginInvoke(Refresh);

    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnGotKeyboardFocus(e);
        if (_capturing) return;
        _capturing = true;
        App.Hotkeys.Suspend();   // aussi pour les macros : F6, Impr. écran… doivent pouvoir être saisis
        Text = "Appuyez sur une combinaison…";
    }

    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnLostKeyboardFocus(e);
        if (!_capturing) return;
        _capturing = false;
        App.Hotkeys.Resume();
        Refresh();
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        e.Handled = true;
        var key = e.Key switch { Key.System => e.SystemKey, Key.ImeProcessed => e.ImeProcessedKey, Key.DeadCharProcessed => e.DeadCharProcessedKey, _ => e.Key };
        var mods = Keyboard.Modifiers;

        if (key == Key.Escape && mods == ModifierKeys.None) { EndCapture(); return; }
        if ((key is Key.Back or Key.Delete) && mods == ModifierKeys.None && !IsMacroKey)
        {
            Hotkey = new Hotkey();
            EndCapture();
            return;
        }
        if (Core.Hotkey.IsModifierKey(key))
        {
            Text = mods != ModifierKeys.None ? ModText(mods) + " + …" : "Appuyez sur une combinaison…";
            return;
        }
        Hotkey = new Hotkey(mods, key);
        EndCapture();
    }

    protected override void OnPreviewKeyUp(KeyEventArgs e)
    {
        // Impr. écran n'envoie souvent qu'un relâchement de touche.
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (_capturing && key == Key.Snapshot)
        {
            Hotkey = new Hotkey(Keyboard.Modifiers, Key.Snapshot);
            EndCapture();
        }
        e.Handled = true;
    }

    private static string ModText(ModifierKeys m)
    {
        var parts = new List<string>();
        if (m.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
        if (m.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
        if (m.HasFlag(ModifierKeys.Shift)) parts.Add("Maj");
        if (m.HasFlag(ModifierKeys.Windows)) parts.Add("Win");
        return string.Join(" + ", parts);
    }

    private void EndCapture()
    {
        // Rend le focus au conteneur pour terminer la saisie.
        var scope = FocusManager.GetFocusScope(this);
        FocusManager.SetFocusedElement(scope, null);
        Keyboard.ClearFocus();
        Refresh();
    }

    private void Refresh()
    {
        if (_capturing) return;
        Text = IsMacroKey && (Hotkey is null || Hotkey.IsEmpty) ? "Cliquez, puis appuyez sur la touche" : Hotkey?.ToString() ?? "Aucun";
        if (_defaultBorder is null) return;
        bool failed = HotkeyId is not null && App.Hotkeys.IsFailed(HotkeyId);
        BorderBrush = failed ? Brushes.IndianRed : _defaultBorder;
        ToolTip = failed
            ? "Ce raccourci est déjà utilisé par une autre application (ou par Windows). Choisissez-en un autre."
            : "Cliquez puis appuyez sur la combinaison voulue.\nRetour arrière : supprimer • Échap : annuler";
    }
}
