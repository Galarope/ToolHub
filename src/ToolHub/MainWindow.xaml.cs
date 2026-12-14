using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using ToolHub.Core;
using Wpf.Ui.Controls;

namespace ToolHub;

public sealed record NavEntry(string Key, string Title, SymbolRegular Icon, string Group, Func<FrameworkElement> Factory);

public partial class MainWindow : FluentWindow
{
    private readonly Dictionary<string, FrameworkElement> _pages = new();
    private readonly List<NavEntry> _entries;
    private bool _syncing;
    private bool _reallyClose;

    public MainWindow(List<NavEntry> entries)
    {
        InitializeComponent();
        // Petit écran : la fenêtre ne dépasse pas la zone de travail.
        Height = Math.Min(Height, Math.Max(MinHeight, SystemParameters.WorkArea.Height - 40));
        _entries = entries;
        var main = entries.Where(e => e.Group != "").ToList();
        var view = new ListCollectionView(main);
        view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(NavEntry.Group)));
        Nav.ItemsSource = view;
        BottomNav.ItemsSource = entries.Where(e => e.Group == "").ToList();
        SourceInitialized += (_, _) => FileDrop.Enable(this);
    }

    public void Navigate(string key)
    {
        var entry = _entries.FirstOrDefault(e => e.Key == key);
        if (entry is null) return;
        _syncing = true;
        Nav.SelectedItem = Nav.Items.Cast<NavEntry>().FirstOrDefault(e => e.Key == key);
        BottomNav.SelectedItem = BottomNav.Items.Cast<NavEntry>().FirstOrDefault(e => e.Key == key);
        _syncing = false;
        ShowPage(entry);
    }

    private void OnNavSelected(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || e.AddedItems.Count == 0 || e.AddedItems[0] is not NavEntry entry) return;
        _syncing = true;
        if (sender == Nav) BottomNav.SelectedItem = null; else Nav.SelectedItem = null;
        _syncing = false;
        ShowPage(entry);
    }

    private void ShowPage(NavEntry entry)
    {
        if (!_pages.TryGetValue(entry.Key, out var page))
        {
            try { page = entry.Factory(); }
            catch (Exception ex)
            {
                Log.Error($"Ouverture de la page {entry.Key}", ex);
                page = new System.Windows.Controls.TextBlock { Text = "Erreur à l'ouverture de cet outil : " + ex.Message, Margin = new Thickness(32), TextWrapping = TextWrapping.Wrap };
            }
            _pages[entry.Key] = page;
        }
        PageHost.Content = page;
        if (page is INavigationAware aware) aware.OnNavigatedTo();
        App.Stats.ToolOpened(entry.Key);
        CurrentKey = entry.Key;
    }

    public string CurrentKey { get; private set; } = "";

    public IEnumerable<string> Keys => _entries.Select(e => e.Key);

    // ---------- Mise à jour ----------
    public void ShowUpdateBanner(DateTime builtAt, string? notes)
    {
        UpdateTitle.Text = $"Une nouvelle version de ToolHub est prête (compilée le {builtAt:dd/MM à HH:mm})";
        UpdateNotes.Text = string.IsNullOrWhiteSpace(notes) ? "Relancez pour l'utiliser : vous reviendrez sur cette page." : notes.Trim();
        UpdateBanner.Visibility = Visibility.Visible;
    }

    private void OnApplyUpdate(object sender, RoutedEventArgs e) => App.ApplyUpdate();

    private void OnDismissUpdate(object sender, RoutedEventArgs e) => UpdateBanner.Visibility = Visibility.Collapsed;

    public FrameworkElement? CurrentPage => PageHost.Content as FrameworkElement;

    public void ShowAndActivate()
    {
        if (_reallyClose) return; // fenêtre déjà fermée (ToolHub en train de quitter)
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        Topmost = true; Topmost = false;
        Focus();
    }

    public void CloseForReal() { _reallyClose = true; Close(); }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_reallyClose && App.Settings.General.CloseToTray)
        {
            e.Cancel = true;
            Hide();
            App.Settings.Flush();
            return;
        }
        base.OnClosing(e);
    }
}

/// <summary>Page qui veut être prévenue quand elle s'affiche (rafraîchissement des données).</summary>
public interface INavigationAware
{
    void OnNavigatedTo();
}

/// <summary>Page qui accepte des fichiers glissés depuis l'Explorateur.</summary>
public interface IFileDropTarget
{
    void OnFilesDropped(string[] paths);
}
