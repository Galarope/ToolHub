using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using ToolHub.Core;

namespace ToolHub.Features.SettingsPage;

public sealed class HotkeyRow(HotkeyDef def) : ObservableObject
{
    public HotkeyDef Def { get; } = def;
    public Hotkey Hotkey
    {
        get => Def.Get();
        set
        {
            if (value.Equals(Def.Get())) return;
            Def.Set(value);
            OnPropertyChanged();
        }
    }
    public void Refresh() => OnPropertyChanged(nameof(Hotkey));
}

/// <summary>Un outil dans la liste « Menu » des paramètres.</summary>
public sealed class MenuRow(NavEntry entry) : ObservableObject
{
    public NavEntry Entry { get; } = entry;
    public string Title => Entry.Title;
    public Wpf.Ui.Controls.SymbolRegular Icon => Entry.Icon;
    public string Group => Entry.Group;
    public bool CanHide => NavPrefs.CanHide(Entry.Key);

    public bool IsFavorite
    {
        get => NavPrefs.IsFavorite(Entry.Key);
        set => NavPrefs.SetFavorite(Entry.Key, value);
    }

    public bool IsShown
    {
        get => !NavPrefs.IsHidden(Entry.Key);
        set => NavPrefs.SetHidden(Entry.Key, !value);
    }

    public void Refresh()
    {
        OnPropertyChanged(nameof(IsFavorite));
        OnPropertyChanged(nameof(IsShown));
    }
}

public partial class SettingsPage : UserControl, INavigationAware
{
    public GeneralSettings G => App.Settings.General;
    public List<MenuRow> MenuRows { get; } = App.NavEntries.Where(e => e.Group != "").Select(e => new MenuRow(e)).ToList();
    public List<HotkeyRow> Hotkeys { get; } = App.HotkeyDefs.Select(d => new HotkeyRow(d)).ToList();
    public string DataDir => AppPaths.DataDir;
    public string VersionText => $"ToolHub {typeof(App).Assembly.GetName().Version?.ToString(3)}  •  .NET {Environment.Version}";

    private bool _syncAccent;

    public SettingsPage()
    {
        InitializeComponent();
        DataContext = this;
        BuildAccentSwatches();
        // Le menu peut aussi changer par clic droit dans la navigation.
        G.FavoriteTools.CollectionChanged += (_, _) => { foreach (var r in MenuRows) r.Refresh(); };
        G.HiddenTools.CollectionChanged += (_, _) => { foreach (var r in MenuRows) r.Refresh(); };
    }

    private void OnResetMenu(object sender, RoutedEventArgs e) => NavPrefs.Reset();

    public void OnNavigatedTo()
    {
        foreach (var r in Hotkeys) r.Refresh();
        SyncAccent();
    }

    // ---------- Couleur d'accentuation ----------
    private void BuildAccentSwatches()
    {
        Color system;
        try { system = Wpf.Ui.Appearance.ApplicationAccentColorManager.GetColorizationColor(); }
        catch { system = Color.FromRgb(0, 120, 212); }
        AddSwatch("Couleur de Windows", "", system, new Wpf.Ui.Controls.SymbolIcon(Wpf.Ui.Controls.SymbolRegular.Window24) { FontSize = 13, Foreground = Brushes.White });
        foreach (var (name, hex) in ThemePalette.Accents)
            if (ThemePalette.TryParse(hex, out var c)) AddSwatch(name, hex, c);
        SyncAccent();
    }

    private void AddSwatch(string name, string hex, Color color, object? content = null)
    {
        var rb = new RadioButton
        {
            Style = (Style)FindResource("AccentSwatch"), Background = new SolidColorBrush(color),
            Tag = hex, ToolTip = name + (hex.Length > 0 ? "  " + hex : ""), Content = content,
        };
        rb.Checked += (_, _) =>
        {
            if (_syncAccent) return;
            G.AccentColor = hex;
            SyncAccent();
        };
        AccentSwatches.Children.Add(rb);
    }

    /// <summary>Coche la pastille de la couleur en cours et l'affiche dans le champ.</summary>
    private void SyncAccent()
    {
        _syncAccent = true;
        foreach (var rb in AccentSwatches.Children.OfType<RadioButton>())
            rb.IsChecked = string.Equals((string)rb.Tag, G.AccentColor, StringComparison.OrdinalIgnoreCase);
        if (!AccentHex.IsKeyboardFocusWithin) AccentHex.Text = G.AccentColor;
        _syncAccent = false;
    }

    private void OnAccentHexChanged(object sender, TextChangedEventArgs e)
    {
        if (_syncAccent || !IsLoaded) return;
        var text = AccentHex.Text.Trim();
        // On n'applique qu'une couleur complète ; un champ vide revient à la couleur de Windows.
        string? value = text.Length == 0 ? "" : ThemePalette.TryParse(text, out var c) ? ThemePalette.ToHex(c) : null;
        if (value is null || value == G.AccentColor) return;
        G.AccentColor = value;
        SyncAccent();
    }

    private void OnAccentPick(object sender, RoutedEventArgs e)
    {
        var r = SelectionOverlay.Pick(PickMode.Color, "Cliquez sur la couleur à utiliser pour ToolHub");
        if (r is null) return;
        G.AccentColor = ThemePalette.ToHex(r.Color);
        AccentHex.Text = G.AccentColor;
        SyncAccent();
    }

    private void OnOpenData(object sender, RoutedEventArgs e) => Process.Start("explorer.exe", $"\"{AppPaths.DataDir}\"");

    private void OnOpenLog(object sender, RoutedEventArgs e)
    {
        if (File.Exists(AppPaths.LogFile)) Process.Start(new ProcessStartInfo(AppPaths.LogFile) { UseShellExecute = true });
        else Process.Start("explorer.exe", $"\"{AppPaths.LocalDir}\"");
    }

    private void OnResetStats(object sender, RoutedEventArgs e)
    {
        if (System.Windows.MessageBox.Show("Remettre toutes les statistiques à zéro ?", "ToolHub", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
            App.Stats.Reset();
    }
}
