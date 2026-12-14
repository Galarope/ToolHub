using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using ToolHub.Core;
using Wpf.Ui.Controls;

namespace ToolHub;

public sealed record NavEntry(string Key, string Title, SymbolRegular Icon, string Group, Func<FrameworkElement> Factory);

/// <summary>Entrée affichée dans le menu : l'outil et la section où il apparaît (sa catégorie, ou « Favoris »).</summary>
public sealed class NavItem(NavEntry entry, string section)
{
    public NavEntry Entry { get; } = entry;
    public string Section { get; } = section;
    public string Key => Entry.Key;
    public string Title => Entry.Title;
    public SymbolRegular Icon => Entry.Icon;
    /// <summary>Catégorie d'origine : donne la couleur de l'icône, même dans les favoris.</summary>
    public string Group => Entry.Group;
}

public partial class MainWindow : FluentWindow
{
    public const string FavoritesSection = "Favoris";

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
        BuildNav();
        BottomNav.ItemsSource = entries.Where(e => e.Group == "").ToList();
        var g = App.Settings.General;
        g.FavoriteTools.CollectionChanged += (_, _) => BuildNav();
        g.HiddenTools.CollectionChanged += (_, _) => BuildNav();
        g.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(GeneralSettings.CompactNav)) ApplyCompact(); };
        ApplyCompact();
        SourceInitialized += (_, _) => FileDrop.Enable(this);
    }

    /// <summary>Favoris en tête (dans l'ordre choisi), puis les catégories sans les outils masqués.</summary>
    private void BuildNav()
    {
        var g = App.Settings.General;
        var main = _entries.Where(e => e.Group != "").ToList();
        var favorites = g.FavoriteTools.Select(k => main.FirstOrDefault(e => e.Key == k)).OfType<NavEntry>().ToList();
        var items = favorites.Select(e => new NavItem(e, FavoritesSection))
            .Concat(main.Where(e => !favorites.Contains(e) && !g.HiddenTools.Contains(e.Key)).Select(e => new NavItem(e, e.Group)))
            .ToList();
        var view = new ListCollectionView(items);
        view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(NavItem.Section)));
        _syncing = true;
        Nav.ItemsSource = view;
        Nav.SelectedItem = items.FirstOrDefault(i => i.Key == CurrentKey);
        _syncing = false;
    }

    /// <summary>Entrées visibles dans le menu principal, dans l'ordre (pour les tests).</summary>
    public IEnumerable<NavItem> MenuItems => Nav.Items.Cast<NavItem>();

    /// <summary>Menu réduit aux icônes : plus de place pour le contenu, le nom apparaît au survol.</summary>
    private void ApplyCompact()
    {
        bool compact = App.Settings.General.CompactNav;
        NavColumn.Width = new GridLength(compact ? 64 : 236);
        Resources["NavTextVis"] = compact ? Visibility.Collapsed : Visibility.Visible;
        Resources["NavSepVis"] = compact ? Visibility.Visible : Visibility.Collapsed;
        Resources["NavTipOn"] = compact;
        CompactIcon.Symbol = compact ? SymbolRegular.PanelLeftExpand24 : SymbolRegular.PanelLeftContract24;
        CompactBtn.ToolTip = compact ? "Agrandir le menu" : "Réduire le menu aux icônes";
    }

    private void OnToggleCompact(object sender, RoutedEventArgs e) => App.Settings.General.CompactNav = !App.Settings.General.CompactNav;

    /// <summary>Sans ça, le clic droit sélectionne l'outil et ouvre sa page.</summary>
    private void OnNavRightDown(object sender, System.Windows.Input.MouseButtonEventArgs e) => e.Handled = true;

    /// <summary>Clic droit sur un outil : favoris, ordre, masquer.</summary>
    private void OnNavRightClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject src || ItemsControl.ContainerFromElement(Nav, src) is not ListBoxItem container
            || container.DataContext is not NavItem item) return;
        var g = App.Settings.General;
        var key = item.Key;
        var menu = new System.Windows.Controls.ContextMenu { PlacementTarget = container, Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint };
        void Add(string header, SymbolRegular icon, Action action, bool enabled = true)
        {
            var mi = new System.Windows.Controls.MenuItem { Header = header, Icon = new SymbolIcon(icon), IsEnabled = enabled };
            mi.Click += (_, _) => action();
            menu.Items.Add(mi);
        }

        if (NavPrefs.IsFavorite(key))
        {
            int i = g.FavoriteTools.IndexOf(key);
            Add("Retirer des favoris", SymbolRegular.StarOff24, () => NavPrefs.SetFavorite(key, false));
            Add("Monter", SymbolRegular.ArrowUp24, () => NavPrefs.MoveFavorite(key, -1), i > 0);
            Add("Descendre", SymbolRegular.ArrowDown24, () => NavPrefs.MoveFavorite(key, +1), i < g.FavoriteTools.Count - 1);
        }
        else Add("Ajouter aux favoris", SymbolRegular.Star24, () => NavPrefs.SetFavorite(key, true));
        if (NavPrefs.CanHide(key))
            Add("Masquer du menu", SymbolRegular.EyeOff24, () =>
            {
                NavPrefs.SetHidden(key, true);
                App.Tray.Notify($"« {item.Title} » est masqué du menu", "Il reste dans la palette de commandes. Pour le réafficher : Paramètres > Menu.");
            });
        menu.Items.Add(new Separator());
        Add(g.CompactNav ? "Agrandir le menu" : "Réduire le menu aux icônes", g.CompactNav ? SymbolRegular.PanelLeftExpand24 : SymbolRegular.PanelLeftContract24,
            () => g.CompactNav = !g.CompactNav);
        Add("Personnaliser le menu…", SymbolRegular.Navigation24, () => Navigate("settings"));
        menu.IsOpen = true;
        e.Handled = true;
    }

    public void Navigate(string key)
    {
        var entry = _entries.FirstOrDefault(e => e.Key == key);
        if (entry is null) return;
        _syncing = true;
        Nav.SelectedItem = Nav.Items.Cast<NavItem>().FirstOrDefault(e => e.Key == key);
        BottomNav.SelectedItem = BottomNav.Items.Cast<NavEntry>().FirstOrDefault(e => e.Key == key);
        _syncing = false;
        ShowPage(entry);
    }

    private void OnNavSelected(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || e.AddedItems.Count == 0) return;
        var entry = e.AddedItems[0] switch { NavItem i => i.Entry, NavEntry n => n, _ => null };
        if (entry is null) return;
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
