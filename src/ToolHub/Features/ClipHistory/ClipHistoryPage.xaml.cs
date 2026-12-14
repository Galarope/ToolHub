using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using ToolHub.Core;

namespace ToolHub.Features.ClipHistory;

public partial class ClipHistoryPage : UserControl, INavigationAware, INotifyPropertyChanged
{
    public ClipboardSettings S => App.Settings.Clipboard;
    private readonly ICollectionView _view;

    public event PropertyChangedEventHandler? PropertyChanged;

    public ClipHistoryPage()
    {
        InitializeComponent();
        DataContext = this;
        _view = CollectionViewSource.GetDefaultView(App.ClipHistory.Items);
        List.ItemsSource = _view;
        App.ClipHistory.Changed += (_, _) => Dispatcher.BeginInvoke(Update);
        S.PropertyChanged += (_, _) => Update();
        Update();
    }

    public string StatusText
    {
        get
        {
            var service = App.ClipHistory;
            if (!S.Enabled) return "Désactivé : les copies ne sont pas enregistrées.";
            if (!service.IsListening) return "Écoute du presse-papiers impossible (voir le journal).";
            int n = service.Items.Count, pinned = service.Items.Count(i => i.Pinned);
            return $"Actif : {n} élément(s)" + (pinned > 0 ? $", dont {pinned} épinglé(s)" : "") + ".";
        }
    }

    public void OnNavigatedTo() { App.ClipHistory.TouchAll(); Update(); }

    private void Update()
    {
        string open = App.HotkeyText("clipboard"), plain = App.HotkeyText("clipboard.plain");
        Subtitle.Text = "Tout ce que vous copiez est gardé ici. "
            + (open.Length > 0 ? $"{open} ouvre l'historique par-dessus n'importe quelle application et colle l'élément choisi. " : "")
            + (plain.Length > 0 ? $"{plain} colle le presse-papiers en texte brut, sans mise en forme." : "");
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(StatusText)));
        bool empty = _view.IsEmpty;
        EmptyText.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        EmptyText.Text = App.ClipHistory.Items.Count == 0 ? "Rien pour l'instant : copiez du texte, une image ou des fichiers." : "Aucun élément ne correspond.";
    }

    private void ApplyFilter()
    {
        var q = SearchBox.Text.Trim();
        int kind = KindFilter.SelectedIndex;
        _view.Filter = q.Length == 0 && kind <= 0 ? null : o => o is ClipItem c && c.Matches(q) && kind switch
        {
            1 => c.Kind == ClipKind.Text,
            2 => c.Kind == ClipKind.Image,
            3 => c.Kind == ClipKind.Files,
            4 => c.Pinned,
            _ => true,
        };
        Update();
    }

    private void OnSearch(object sender, TextChangedEventArgs e) => ApplyFilter();
    private void OnFilterChanged(object sender, SelectionChangedEventArgs e) { if (IsLoaded) ApplyFilter(); }

    private static ClipItem? ItemOf(object sender) => (sender as FrameworkElement)?.DataContext as ClipItem;

    private void OnCopy(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender) is { } c && App.ClipHistory.SetClipboard(c, plain: false))
            App.Tray.Notify("Copié", "L'élément est dans le presse-papiers.");
    }

    private void OnDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (List.SelectedItem is ClipItem c) App.ClipHistory.SetClipboard(c, plain: false);
    }

    private void OnPin(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender) is { } c) { App.ClipHistory.TogglePin(c); if (KindFilter.SelectedIndex == 4) _view.Refresh(); Update(); }
    }

    private void OnDelete(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender) is { } c) App.ClipHistory.Remove(c);
    }

    private void OnShowFile(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender) is not { } c) return;
        var path = c.Kind == ClipKind.Image ? c.ImagePath : c.Paths.FirstOrDefault();
        if (!string.IsNullOrEmpty(path)) ShellUtil.ShowInFolder(path);
    }

    private void OnClear(object sender, RoutedEventArgs e)
    {
        if (App.ClipHistory.Items.All(i => i.Pinned)) return;
        var r = System.Windows.MessageBox.Show("Effacer l'historique du presse-papiers ? Les éléments épinglés sont gardés.", "ToolHub",
            MessageBoxButton.OKCancel, MessageBoxImage.Question);
        if (r == MessageBoxResult.OK) App.ClipHistory.ClearUnpinned();
    }
}
