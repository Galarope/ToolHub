using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using ToolHub.Core;

namespace ToolHub.Features.ClipHistory;

/// <summary>Fenêtre rapide de l'historique : on choisit un élément, il est collé dans l'application d'avant.</summary>
public partial class ClipPopup : Window
{
    private static ClipPopup? _current;
    private readonly ClipHistoryService _service;
    private readonly IntPtr _target;
    private bool _closing;

    private ClipPopup(ClipHistoryService service, IntPtr target)
    {
        InitializeComponent();
        _service = service;
        _target = target;
        service.TouchAll();
        Refresh();
        Deactivated += (_, _) => SafeClose();
        Closing += (_, _) => _closing = true; // fermeture venue d'ailleurs (sortie de ToolHub…)
        Loaded += (_, _) => FocusQuery();
    }

    public static void Toggle(ClipHistoryService service)
    {
        if (_current is not null) { _current.SafeClose(); return; }
        // Fenêtre où coller : celle qui était au premier plan avant l'ouverture.
        var target = Native.GetForegroundWindow();
        var w = new ClipPopup(service, target);
        _current = w;
        w.Closed += (_, _) => { if (_current == w) _current = null; };
        Native.PlaceNearTop(w, w.Width, 0.18);
        w.Show();
        w.Activate();
        Native.SetForegroundWindow(new WindowInteropHelper(w).Handle);
    }

    /// <summary>Curseur dans la zone de recherche, une fois la fenêtre réellement affichée.</summary>
    private void FocusQuery() => Dispatcher.BeginInvoke(() =>
    {
        if (!IsVisible || _closing) return;
        Query.Focus();
        Keyboard.Focus(Query);
    }, System.Windows.Threading.DispatcherPriority.Input);

    private void SafeClose()
    {
        if (_closing) return;
        _closing = true;
        Close();
    }

    private void Refresh(ClipItem? keep = null)
    {
        int oldIndex = Results.SelectedIndex;
        var list = _service.Items.Where(i => i.Matches(Query.Text)).ToList();
        Results.ItemsSource = list;
        if (list.Count > 0)
        {
            int idx = keep is not null ? list.IndexOf(keep) : -1;
            Results.SelectedIndex = idx >= 0 ? idx : Math.Clamp(oldIndex, 0, list.Count - 1);
            Results.ScrollIntoView(Results.SelectedItem);
        }
        Empty.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Results.Visibility = list.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        Empty.Text = _service.Items.Count == 0
            ? (App.Settings.Clipboard.Enabled ? "L'historique est vide : copiez quelque chose (Ctrl+C) et il apparaîtra ici." : "L'historique du presse-papiers est désactivé (page Presse-papiers de ToolHub).")
            : "Aucun élément ne correspond.";
    }

    private void OnQueryChanged(object sender, TextChangedEventArgs e) { Results.SelectedIndex = 0; Refresh(); }

    private void OnQueryKey(object sender, KeyEventArgs e)
    {
        int n = Results.Items.Count;
        bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        switch (e.Key)
        {
            case Key.Escape:
                e.Handled = true; SafeClose(); break;
            case Key.Down when n > 0:
                e.Handled = true; Move(1); break;
            case Key.Up when n > 0:
                e.Handled = true; Move(-1); break;
            case Key.PageDown when n > 0:
                e.Handled = true; Results.SelectedIndex = Math.Min(n - 1, Results.SelectedIndex + 6); Results.ScrollIntoView(Results.SelectedItem); break;
            case Key.PageUp when n > 0:
                e.Handled = true; Results.SelectedIndex = Math.Max(0, Results.SelectedIndex - 6); Results.ScrollIntoView(Results.SelectedItem); break;
            case Key.Enter:
                e.Handled = true;
                if (Results.SelectedItem is ClipItem c) PasteItem(c, Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
                break;
            case Key.Delete when Results.SelectedItem is ClipItem del && (Query.Text.Length == 0 || ctrl || Query.CaretIndex == Query.Text.Length):
                e.Handled = true; _service.Remove(del); Refresh(); break;
            case Key.P when ctrl && Results.SelectedItem is ClipItem pin:
                e.Handled = true; _service.TogglePin(pin); Refresh(pin); break;
            case Key.C when ctrl && Query.SelectionLength == 0 && Results.SelectedItem is ClipItem copy:
                // Ctrl+C : copier sans coller.
                e.Handled = true; _service.SetClipboard(copy, plain: false); SafeClose(); break;
        }
    }

    private void Move(int delta)
    {
        int n = Results.Items.Count;
        Results.SelectedIndex = (Results.SelectedIndex + delta + n) % n;
        Results.ScrollIntoView(Results.SelectedItem);
    }

    private void OnResultClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject d && ItemsControl.ContainerFromElement(Results, d) is ListBoxItem { DataContext: ClipItem c })
            PasteItem(c, Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
    }

    private void PasteItem(ClipItem item, bool plain)
    {
        SafeClose();
        _service.Paste(item, plain, _target);
    }
}
