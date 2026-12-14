using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using ToolHub.Core;

namespace ToolHub.Features.AppUpdates;

public partial class AppUpdatesPage : UserControl, INavigationAware
{
    public UpdatesSettings S => App.Settings.Updates;
    private List<AppUpdate> _all = [];
    private ICollectionView? _view;
    private bool _checking, _updating, _stopRequested;
    private CancellationTokenSource? _checkCts;

    public AppUpdatesPage()
    {
        InitializeComponent();
        DataContext = this;
        UpdateUi();
    }

    public void OnNavigatedTo()
    {
        if (_all.Count == 0 && WingetService.Last is { } last) Show(last);
        else if (WingetService.Last is null && !_checking) StartCheck();
        UpdateUi();
    }

    /// <summary>Lance une vérification (depuis la page ou la palette).</summary>
    public void StartCheck() => _ = CheckAsync();

    private void OnCheck(object sender, RoutedEventArgs e) => StartCheck();

    private async Task CheckAsync()
    {
        if (_checking || _updating) return;
        _checking = true;
        _checkCts = new CancellationTokenSource();
        CheckText.Text = "Recherche des mises à jour… (winget peut prendre une dizaine de secondes)";
        UpdateUi();
        try
        {
            var r = await WingetService.CheckAsync(S.IncludeUnknown, _checkCts.Token);
            if (r.Error is not null) { CheckText.Text = r.Error; return; }
            S.LastCheck = DateTime.Now;
            Show(r);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Log.Error("winget upgrade", ex);
            CheckText.Text = "Vérification impossible : " + ex.Message;
        }
        finally
        {
            _checking = false;
            UpdateUi();
        }
    }

    private void Show(WingetCheck r)
    {
        _all = r.Updates;
        _view = CollectionViewSource.GetDefaultView(_all);
        ApplyFilter();
        List.ItemsSource = _view;
        foreach (var u in _all) u.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(AppUpdate.IsSelected)) UpdateUi(); };
        int visible = _all.Count(u => !u.IsIgnored);
        string when = WingetService.LastTime is { } t ? (t.Date == DateTime.Today ? "aujourd'hui à " + t.ToString("HH:mm") : t.ToString("dd/MM à HH:mm")) : "";
        CheckText.Text = (visible == 0 ? "Tout est à jour." : $"{visible} mise(s) à jour disponible(s).")
            + (r.UnknownCount > 0 && !S.IncludeUnknown ? $" {r.UnknownCount} logiciel(s) de version inconnue non affiché(s)." : "")
            + (when.Length > 0 ? $"  Vérifié {when}." : "");
        UpdateUi();
    }

    private void ApplyFilter()
    {
        if (_view is null) return;
        bool showIgnored = ShowIgnored.IsChecked == true;
        _view.Filter = showIgnored ? null : o => o is AppUpdate u && !u.IsIgnored;
    }

    private void OnShowIgnored(object sender, RoutedEventArgs e) { ApplyFilter(); UpdateUi(); }

    private void UpdateUi()
    {
        int selected = _all.Count(u => u.IsSelected && !u.IsIgnored && u.CanUpdate);
        UpdateBtn.Content = selected > 0 ? $"Mettre à jour la sélection ({selected})" : "Mettre à jour la sélection";
        UpdateBtn.IsEnabled = selected > 0 && !_updating && !_checking;
        CheckBtn.IsEnabled = !_checking && !_updating;
        SelectAllBtn.IsEnabled = !_updating && _all.Count > 0;
        Busy.Visibility = _checking ? Visibility.Visible : Visibility.Collapsed;
        StopBtn.Visibility = _updating ? Visibility.Visible : Visibility.Collapsed;
        StopBtn.IsEnabled = !_stopRequested;
        bool empty = _view is null || _view.IsEmpty;
        EmptyText.Visibility = empty && !_checking ? Visibility.Visible : Visibility.Collapsed;
        EmptyText.Text = _view is null ? "Cliquez sur « Vérifier » pour chercher les nouvelles versions de vos logiciels."
            : _all.Count == 0 ? "Aucune mise à jour : vos logiciels connus de winget sont à jour."
            : "Il ne reste que des logiciels ignorés (cochez « Afficher les ignorés » pour les voir).";
        List.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnItemChecked(object sender, RoutedEventArgs e) => UpdateUi();

    private void OnSelectAll(object sender, RoutedEventArgs e)
    {
        var candidates = _all.Where(u => !u.IsIgnored && u.CanUpdate).ToList();
        bool all = candidates.All(u => u.IsSelected);
        foreach (var u in candidates) u.IsSelected = !all;
        UpdateUi();
    }

    private void OnIgnore(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not AppUpdate u) return;
        var ignored = S.Ignored;
        if (u.IsIgnored)
        {
            foreach (var x in ignored.Where(x => x.Equals(u.Id, StringComparison.OrdinalIgnoreCase)).ToList()) ignored.Remove(x);
            u.IsIgnored = false;
        }
        else
        {
            ignored.Add(u.Id);
            u.IsIgnored = true;
            u.IsSelected = false;
        }
        _view?.Refresh();
        UpdateUi();
    }

    private void OnStop(object sender, RoutedEventArgs e)
    {
        _stopRequested = true;
        RunText.Text = "Arrêt après le logiciel en cours…";
        UpdateUi();
    }

    private async void OnUpdate(object sender, RoutedEventArgs e)
    {
        var queue = _all.Where(u => u.IsSelected && !u.IsIgnored && u.CanUpdate).ToList();
        if (queue.Count == 0 || _updating) return;
        _updating = true;
        _stopRequested = false;
        foreach (var u in queue) { u.State = UpdateState.Waiting; u.Status = "En attente"; }
        UpdateUi();
        int ok = 0, failed = 0, reboot = 0;
        try
        {
            for (int i = 0; i < queue.Count; i++)
            {
                var u = queue[i];
                if (_stopRequested) { u.State = UpdateState.None; u.Status = ""; continue; }
                RunText.Text = $"{i + 1}/{queue.Count} : {u.Name}";
                u.State = UpdateState.Running;
                u.Status = "Préparation…";
                WingetOutcome r;
                try
                {
                    r = await WingetService.UpgradeAsync(u, s => Dispatcher.BeginInvoke(() => { if (u.State == UpdateState.Running) u.Status = s; }));
                }
                catch (Exception ex)
                {
                    Log.Error("winget upgrade " + u.Id, ex);
                    r = new WingetOutcome(false, false, ex.Message);
                }
                u.State = r.Success ? UpdateState.Done : UpdateState.Failed;
                u.Status = r.Message;
                if (r.Success) { ok++; u.IsSelected = false; App.Stats.Add(StatKeys.AppsUpdated); if (r.RebootRequired) reboot++; }
                else failed++;
                Log.Info($"winget upgrade {u.Id} : {(r.Success ? "OK" : "échec")} ({r.Message})");
            }
        }
        finally
        {
            _updating = false;
            _stopRequested = false;
            var summary = $"{ok} logiciel(s) mis à jour" + (failed > 0 ? $", {failed} échec(s)" : "") + (reboot > 0 ? $". Redémarrez le PC pour terminer {reboot} installation(s)." : ".");
            RunText.Text = summary;
            UpdateUi();
            if (!App.Shell.IsVisible || App.Shell.WindowState == WindowState.Minimized)
                App.Tray.Notify("Mises à jour des logiciels", summary, () => { App.Shell.ShowAndActivate(); App.Shell.Navigate("appupdates"); }, warning: failed > 0);
        }
    }
}
