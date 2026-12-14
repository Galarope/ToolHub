using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ToolHub.Core;

namespace ToolHub.Features.Palette;

/// <summary>Palette de commandes : une zone de recherche qui lance n'importe quel outil ou action.</summary>
public partial class PaletteWindow : Window
{
    private static PaletteWindow? _current;
    private readonly List<PaletteCommand> _commands;
    private bool _closing;

    private PaletteWindow()
    {
        InitializeComponent();
        _commands = PaletteCatalog.Build();
        Refresh();
        Deactivated += (_, _) => SafeClose();
        Closing += (_, _) => _closing = true; // fermeture venue d'ailleurs (sortie de ToolHub…)
        Loaded += (_, _) => FocusQuery();
    }

    /// <summary>Ouvre la palette (ou la ferme si elle est déjà ouverte).</summary>
    public static void Toggle()
    {
        if (_current is not null) { _current.SafeClose(); return; }
        var w = new PaletteWindow();
        _current = w;
        w.Closed += (_, _) => { if (_current == w) _current = null; };
        Native.PlaceNearTop(w, w.Width, 0.2);
        w.Show();
        w.Activate();
        Native.SetForegroundWindow(new System.Windows.Interop.WindowInteropHelper(w).Handle);
    }

    public static bool IsOpen => _current is not null;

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

    private void Refresh()
    {
        var ranked = PaletteMatcher.Rank(_commands, Query.Text, App.Settings.General.PaletteUsage);
        Results.ItemsSource = ranked;
        if (ranked.Count > 0) Results.SelectedIndex = 0;
        Footer.Text = ranked.Count == 0 ? "Aucune commande ne correspond." : "↑ ↓ pour choisir · Entrée pour lancer · Échap pour fermer";
    }

    private void OnQueryChanged(object sender, TextChangedEventArgs e) => Refresh();

    private void OnQueryKey(object sender, KeyEventArgs e)
    {
        int n = Results.Items.Count;
        switch (e.Key)
        {
            case Key.Escape:
                e.Handled = true;
                SafeClose();
                break;
            case Key.Down when n > 0:
                e.Handled = true;
                Results.SelectedIndex = (Results.SelectedIndex + 1) % n;
                Results.ScrollIntoView(Results.SelectedItem);
                break;
            case Key.Up when n > 0:
                e.Handled = true;
                Results.SelectedIndex = (Results.SelectedIndex - 1 + n) % n;
                Results.ScrollIntoView(Results.SelectedItem);
                break;
            case Key.PageDown when n > 0:
                e.Handled = true;
                Results.SelectedIndex = Math.Min(n - 1, Results.SelectedIndex + 8);
                Results.ScrollIntoView(Results.SelectedItem);
                break;
            case Key.PageUp when n > 0:
                e.Handled = true;
                Results.SelectedIndex = Math.Max(0, Results.SelectedIndex - 8);
                Results.ScrollIntoView(Results.SelectedItem);
                break;
            case Key.Enter:
                e.Handled = true;
                if (Results.SelectedItem is PaletteCommand c) Execute(c);
                break;
        }
    }

    private void OnResultClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject d && ItemsControl.ContainerFromElement(Results, d) is ListBoxItem { DataContext: PaletteCommand c })
            Execute(c);
    }

    private void Execute(PaletteCommand c)
    {
        var usage = App.Settings.General.PaletteUsage;
        usage[c.Id] = usage.GetValueOrDefault(c.Id) + 1;
        App.Settings.Save();
        App.Stats.Add(StatKeys.PaletteCommands);
        Log.Info($"Palette : {c.Id}");
        SafeClose();
        var dispatcher = Application.Current.Dispatcher;
        // Les actions sur l'écran attendent que la palette ait disparu (sinon elle apparaît sur la capture).
        int delay = c.ScreenAction ? 160 : 10;
        _ = Task.Delay(delay).ContinueWith(_ => dispatcher.BeginInvoke(() =>
        {
            try { c.Run(); }
            catch (Exception ex) { Log.Error("Palette : " + c.Id, ex); App.Tray.Notify("Commande impossible", ex.Message, warning: true); }
        }));
    }
}
