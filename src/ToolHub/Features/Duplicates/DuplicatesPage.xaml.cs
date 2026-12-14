using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Win32;
using ToolHub.Core;

namespace ToolHub.Features.Duplicates;

public sealed partial class DriveChoice : ObservableObject
{
    public required string Root { get; init; }
    public required string Label { get; init; }
    [ObservableProperty] private bool _isChecked = true;
}

public sealed record SizeChoice(int Kb, string Label);

public sealed class DupHeaderRow
{
    public required string Title { get; init; }
    public required string Detail { get; init; }
}

public sealed partial class DupFileRow : ObservableObject
{
    public required FileEntry Entry { get; init; }
    public required DuplicateGroup Group { get; init; }
    public string DateText => Entry.Modified.ToString("dd/MM/yyyy HH:mm");
    [ObservableProperty] private bool _isMarked;
    partial void OnIsMarkedChanged(bool value) => Changed?.Invoke();
    public Action? Changed;
}

public sealed partial class DuplicatesViewModel : ObservableObject
{
    public DuplicatesSettings S => App.Settings.Duplicates;
    public ObservableCollection<DriveChoice> Drives { get; } = [];
    public ObservableCollection<object> Rows { get; } = [];
    public List<SizeChoice> SizeChoices { get; } = [new(0, "Tous"), new(100, "100 Ko"), new(1024, "1 Mo"), new(10240, "10 Mo"), new(102400, "100 Mo")];

    [ObservableProperty] private bool _isScanning;
    [ObservableProperty] private bool _hasResults;
    [ObservableProperty] private string _progressText = "";
    [ObservableProperty] private double _progressValue;
    [ObservableProperty] private bool _isIndeterminate = true;
    [ObservableProperty] private string _summary = "";
    [ObservableProperty] private string _deleteText = "Supprimer la sélection";

    public List<DuplicateGroup> Groups { get; set; } = [];

    private static bool IsCloudDrive(DriveInfo d) => CloudFiles.IsCloudDrive(d);

    public DuplicatesViewModel()
    {
        foreach (var d in DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType is DriveType.Fixed or DriveType.Removable))
        {
            var label = string.IsNullOrWhiteSpace(d.VolumeLabel) ? d.Name.TrimEnd('\\') : $"{d.VolumeLabel} ({d.Name.TrimEnd('\\')})";
            // Lecteurs cloud (Google Drive, Dropbox…) : lire leurs fichiers les téléchargerait tous. Décochés par défaut.
            bool cloud = IsCloudDrive(d);
            if (cloud) label += " · cloud";
            Drives.Add(new DriveChoice { Root = d.Name, Label = label, IsChecked = d.DriveType == DriveType.Fixed && !cloud });
        }
    }

    public void UpdateDeleteText()
    {
        var marked = Rows.OfType<DupFileRow>().Where(r => r.IsMarked).ToList();
        DeleteText = marked.Count == 0 ? "Supprimer la sélection" : $"Supprimer {marked.Count} fichier(s) ({Format.Bytes(marked.Sum(r => r.Entry.Size))})";
    }
}

public partial class DuplicatesPage : UserControl
{
    private readonly DuplicatesViewModel _vm = new();
    private CancellationTokenSource? _cts;

    public DuplicatesPage()
    {
        InitializeComponent();
        DataContext = _vm;
    }

    private void OnAddFolder(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog();
        if (dlg.ShowDialog() != true) return;
        _vm.Drives.Add(new DriveChoice { Root = dlg.FolderName, Label = dlg.FolderName });
    }

    private async void OnScan(object sender, RoutedEventArgs e)
    {
        var roots = _vm.Drives.Where(d => d.IsChecked).Select(d => d.Root).ToList();
        if (roots.Count == 0) { _vm.ProgressText = "Cochez au moins un disque ou un dossier."; return; }
        _cts = new CancellationTokenSource();
        _vm.IsScanning = true;
        _vm.HasResults = false;
        _vm.Rows.Clear();
        _vm.IsIndeterminate = true;
        var sw = Stopwatch.StartNew();
        var progress = new Progress<ScanProgress>(p =>
        {
            _vm.IsIndeterminate = p.Total == 0;
            _vm.ProgressValue = p.Total == 0 ? 0 : (double)p.Done / p.Total;
            _vm.ProgressText = p.Total == 0
                ? $"{p.Phase} : {Format.Number(p.Files)} fichiers…  {p.Current}"
                : $"{p.Phase} : {Format.Number(p.Done)} / {Format.Number(p.Total)} candidats…";
        });
        try
        {
            var finder = new DuplicateFinder
            {
                MinSize = Math.Max(1, (long)_vm.S.MinSizeKb * 1024),
                SkipSystemFolders = _vm.S.SkipSystemFolders,
                SkipAppData = _vm.S.SkipAppData,
            };
            _vm.Groups = await finder.FindAsync(roots, progress, _cts.Token);
            ShowResults();
            _vm.ProgressText = $"Analyse terminée en {Format.Duration(sw.Elapsed)}.";
        }
        catch (OperationCanceledException) { _vm.ProgressText = "Recherche annulée."; }
        catch (Exception ex) { _vm.ProgressText = "Erreur : " + ex.Message; Log.Error("Doublons", ex); }
        finally { _vm.IsScanning = false; }
    }

    private void OnCancel(object sender, RoutedEventArgs e) => _cts?.Cancel();

    private void ShowResults()
    {
        _vm.Rows.Clear();
        const int maxGroups = 3000;
        foreach (var g in _vm.Groups.Take(maxGroups))
        {
            _vm.Rows.Add(new DupHeaderRow
            {
                Title = Path.GetFileName(g.Files[0].Path),
                Detail = $"{g.Files.Count} copies × {Format.Bytes(g.Size)}  •  {Format.Bytes(g.Wasted)} récupérables",
            });
            foreach (var f in g.Files)
                _vm.Rows.Add(new DupFileRow { Entry = f, Group = g, Changed = _vm.UpdateDeleteText });
        }
        long wasted = _vm.Groups.Sum(g => g.Wasted);
        _vm.Summary = _vm.Groups.Count == 0
            ? "Aucun doublon trouvé."
            : $"{Format.Number(_vm.Groups.Count)} groupes de doublons • {Format.Bytes(wasted)} récupérables" + (_vm.Groups.Count > maxGroups ? $" (les {maxGroups} plus gros affichés)" : "");
        _vm.HasResults = true;
        _vm.UpdateDeleteText();
    }

    private void OnAutoSelect(object sender, RoutedEventArgs e)
    {
        int mode = AutoMode.SelectedIndex;
        foreach (var grp in _vm.Rows.OfType<DupFileRow>().GroupBy(r => r.Group))
        {
            var rows = grp.ToList();
            var keep = mode switch
            {
                1 => rows.OrderByDescending(r => r.Entry.Modified).First(),
                2 => rows.OrderBy(r => r.Entry.Path.Length).First(),
                _ => rows.OrderBy(r => r.Entry.Modified).First(),
            };
            foreach (var r in rows) r.IsMarked = r != keep;
        }
    }

    private void OnUnselect(object sender, RoutedEventArgs e)
    {
        foreach (var r in _vm.Rows.OfType<DupFileRow>()) r.IsMarked = false;
    }

    private async void OnDelete(object sender, RoutedEventArgs e)
    {
        var marked = _vm.Rows.OfType<DupFileRow>().Where(r => r.IsMarked).ToList();
        if (marked.Count == 0) return;
        // Garde-fou : ne jamais supprimer toutes les copies d'un groupe.
        var unsafeGroups = marked.GroupBy(r => r.Group).Where(g => g.Count() >= g.Key.Files.Count).ToList();
        if (unsafeGroups.Count > 0)
        {
            System.Windows.MessageBox.Show("Pour certains fichiers, toutes les copies sont cochées. Laissez au moins une copie de chaque fichier.",
                "ToolHub", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        long bytes = marked.Sum(r => r.Entry.Size);
        if (System.Windows.MessageBox.Show($"Envoyer {marked.Count} fichier(s) ({Format.Bytes(bytes)}) à la corbeille ?", "ToolHub",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;

        var paths = marked.Select(r => r.Entry.Path).ToList();
        await Task.Run(() => Native.SendToRecycleBin(paths));
        var removed = marked.Where(r => !File.Exists(r.Entry.Path)).ToList();
        App.Stats.Add(StatKeys.DuplicatesRemoved, removed.Count);
        App.Stats.Add(StatKeys.DuplicatesBytes, removed.Sum(r => r.Entry.Size));
        foreach (var r in removed) r.Group.Files.Remove(r.Entry);
        _vm.Groups = _vm.Groups.Where(g => g.Files.Count > 1).ToList();
        ShowResults();
        _vm.ProgressText = $"{removed.Count} fichier(s) envoyé(s) à la corbeille ({Format.Bytes(removed.Sum(r => r.Entry.Size))}).";
    }

    private void OnReveal(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is DupFileRow r)
            Process.Start("explorer.exe", $"/select,\"{r.Entry.Path}\"");
    }
}
