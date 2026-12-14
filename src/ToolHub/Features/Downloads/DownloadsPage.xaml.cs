using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Win32;
using ToolHub.Core;

namespace ToolHub.Features.Downloads;

public sealed partial class DownloadsViewModel : ObservableObject
{
    public DownloadsSettings S => App.Settings.Downloads;
    public System.Collections.ObjectModel.ObservableCollection<SortLogEntry> Log => App.Downloads.LogEntries;
    [ObservableProperty] private string _statusText = "";

    public void Refresh()
    {
        StatusText = App.Downloads.IsWatching
            ? $"Actif. {Format.Number(App.Stats.Get(StatKeys.FilesSorted))} fichiers rangés depuis l'installation."
            : S.Enabled ? "Le dossier surveillé est introuvable." : "Désactivé. Activez-le pour ranger automatiquement les nouveaux fichiers.";
    }
}

public partial class DownloadsPage : UserControl, INavigationAware
{
    private readonly DownloadsViewModel _vm = new();

    public DownloadsPage()
    {
        InitializeComponent();
        DataContext = _vm;
        App.Downloads.StateChanged += (_, _) => Dispatcher.BeginInvoke(_vm.Refresh);
        App.Stats.Changed += (_, _) => _vm.Refresh();
        _vm.Refresh();
    }

    public void OnNavigatedTo() => _vm.Refresh();

    private void OnPickWatch(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { InitialDirectory = _vm.S.WatchFolder };
        if (dlg.ShowDialog() == true) _vm.S.WatchFolder = dlg.FolderName;
    }

    private async void OnSortNow(object sender, RoutedEventArgs e)
    {
        int n = await App.Downloads.SortExistingAsync();
        App.Tray.Notify("Tri terminé", n == 0 ? "Aucun fichier à ranger." : $"{n} fichier(s) rangé(s).");
        _vm.Refresh();
    }

    private void OnAddRule(object sender, RoutedEventArgs e)
        => _vm.S.Rules.Add(new SortRule { Name = "Nouvelle règle", Extensions = "", TargetFolder = Path.Combine(AppPaths.Downloads, "Divers") });

    private void OnResetRules(object sender, RoutedEventArgs e)
    {
        if (System.Windows.MessageBox.Show("Remplacer vos règles par les règles par défaut ?", "ToolHub", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        _vm.S.Rules.Clear();
        foreach (var r in DownloadsSettings.DefaultRules()) _vm.S.Rules.Add(r);
    }

    private static SortRule? RuleOf(object sender) => (sender as FrameworkElement)?.DataContext as SortRule;

    private void OnPickRuleFolder(object sender, RoutedEventArgs e)
    {
        if (RuleOf(sender) is not { } r) return;
        var dlg = new OpenFolderDialog();
        if (Directory.Exists(r.TargetFolder)) dlg.InitialDirectory = r.TargetFolder;
        if (dlg.ShowDialog() == true) r.TargetFolder = dlg.FolderName;
    }

    private void OnRuleUp(object sender, RoutedEventArgs e) => Move(RuleOf(sender), -1);
    private void OnRuleDown(object sender, RoutedEventArgs e) => Move(RuleOf(sender), 1);

    private void Move(SortRule? r, int d)
    {
        if (r is null) return;
        var list = _vm.S.Rules;
        int i = list.IndexOf(r), j = i + d;
        if (i >= 0 && j >= 0 && j < list.Count) list.Move(i, j);
    }

    private void OnRuleDelete(object sender, RoutedEventArgs e)
    {
        if (RuleOf(sender) is { } r) _vm.S.Rules.Remove(r);
    }

    private void OnShowFile(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is SortLogEntry l && File.Exists(l.Destination))
            Process.Start("explorer.exe", $"/select,\"{l.Destination}\"");
    }
}
