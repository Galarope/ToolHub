using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;
using ToolHub.Core;
using Wpf.Ui.Controls;

namespace ToolHub.Features.DiskUsage;

public sealed record DriveItem(string Root, string Label);

public sealed class ListRow
{
    public required string Name { get; init; }
    public required string Path { get; init; }
    public required long Size { get; init; }
    public double Fraction { get; init; }
    public SymbolRegular Icon { get; init; } = SymbolRegular.Folder24;
    public string Detail { get; init; } = "";
    public DirNode? Node { get; init; }
    public string SizeText => Format.Bytes(Size);
}

public partial class DiskUsagePage : UserControl
{
    private CancellationTokenSource? _cts;
    private DiskScanResult? _result;
    private DirNode? _current;

    public DiskUsagePage()
    {
        InitializeComponent();
        var drives = DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType is DriveType.Fixed or DriveType.Removable)
            .Select(d => new DriveItem(d.Name,
                $"{(string.IsNullOrWhiteSpace(d.VolumeLabel) ? "Disque" : d.VolumeLabel)} ({d.Name.TrimEnd('\\')})  —  {Format.Bytes(d.TotalSize - d.TotalFreeSpace)} utilisés sur {Format.Bytes(d.TotalSize)}"))
            .ToList();
        DriveBox.ItemsSource = drives;
        DriveBox.SelectedIndex = 0;
    }

    private void OnPickFolder(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog();
        if (dlg.ShowDialog() != true) return;
        var list = ((List<DriveItem>)DriveBox.ItemsSource).ToList();
        var item = new DriveItem(dlg.FolderName, dlg.FolderName);
        list.Add(item);
        DriveBox.ItemsSource = list;
        DriveBox.SelectedItem = item;
    }

    private async void OnScan(object sender, RoutedEventArgs e)
    {
        if (DriveBox.SelectedItem is not DriveItem d) return;
        _cts = new CancellationTokenSource();
        ScanBtn.IsEnabled = false;
        CancelBtn.Visibility = Visibility.Visible;
        var scanner = new DiskScanner();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        timer.Tick += (_, _) => ProgressText.Text = $"Analyse… {Format.Number(scanner.FilesScanned)} fichiers, {Format.Number(scanner.DirsScanned)} dossiers  •  {scanner.CurrentPath}";
        timer.Start();
        try
        {
            _result = await scanner.ScanAsync(d.Root, _cts.Token);
            App.Stats.Add(StatKeys.DiskScans);
            ProgressText.Text = $"{Format.Bytes(_result.Root.Size)} dans {Format.Number(_result.Root.TotalFiles)} fichiers, analysés en {Format.Duration(_result.Duration)}.";
            ShowNode(_result.Root);
            ShowBottomLists();
        }
        catch (OperationCanceledException) { ProgressText.Text = "Analyse annulée."; }
        catch (Exception ex) { ProgressText.Text = "Erreur : " + ex.Message; Log.Error("Analyse disque", ex); }
        finally
        {
            timer.Stop();
            ScanBtn.IsEnabled = true;
            CancelBtn.Visibility = Visibility.Collapsed;
        }
    }

    private void OnCancel(object sender, RoutedEventArgs e) => _cts?.Cancel();

    private void ShowNode(DirNode node)
    {
        _current = node;
        Map.Node = node;
        EmptyHint.Visibility = Visibility.Collapsed;
        NavBar.Visibility = Visibility.Visible;
        UpBtn.IsEnabled = node.Parent is not null;

        var chain = new List<DirNode>();
        for (var n = node; n is not null; n = n.Parent) chain.Insert(0, n);
        Crumbs.ItemsSource = chain;

        double total = Math.Max(1, node.Size);
        var rows = node.Children.Where(c => c.Size > 0).Select(c => new ListRow
        {
            Name = c.Name, Path = c.FullPath, Size = c.Size, Fraction = c.Size / total, Node = c, Icon = SymbolRegular.Folder24,
        }).ToList();
        if (node.FilesSize > 0)
            rows.Add(new ListRow { Name = $"Fichiers ({Format.Number(node.FileCount)})", Path = node.FullPath, Size = node.FilesSize, Fraction = node.FilesSize / total, Icon = SymbolRegular.Document24 });
        ChildList.ItemsSource = rows.OrderByDescending(r => r.Size).ToList();
    }

    private void ShowBottomLists()
    {
        if (_result is null) return;
        BigFiles.ItemsSource = _result.LargestFiles.Select(f => new ListRow { Name = Path.GetFileName(f.Path), Path = f.Path, Size = f.Size, Icon = SymbolRegular.Document24 }).ToList();
        double max = Math.Max(1, _result.Extensions.FirstOrDefault()?.Size ?? 1);
        ExtList.ItemsSource = _result.Extensions.Take(150).Select(x => new ListRow
        {
            Name = x.Extension, Path = "", Size = x.Size, Fraction = x.Size / max, Detail = $"{Format.Number(x.Count)} fichiers",
        }).ToList();
    }

    private void OnMapClicked(object? sender, DirNode node) => ShowNode(node);

    private void OnUp(object sender, RoutedEventArgs e)
    {
        if (_current?.Parent is { } p) ShowNode(p);
    }

    private void OnCrumb(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is DirNode n) ShowNode(n);
    }

    private void OnChildDouble(object sender, MouseButtonEventArgs e)
    {
        if (ChildList.SelectedItem is ListRow { Node: { } n } && n.Children.Count > 0) ShowNode(n);
    }

    private void OnOpenCurrent(object sender, RoutedEventArgs e)
    {
        if (_current is not null) Process.Start("explorer.exe", $"\"{_current.FullPath}\"");
    }

    private static ListRow? RowOf(object sender) => (sender as FrameworkElement)?.DataContext as ListRow;

    private void OnRevealItem(object sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is { Path.Length: > 0 } r) Process.Start("explorer.exe", $"/select,\"{r.Path}\"");
    }

    private async void OnDeleteItem(object sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is not { } r || r.Path.Length == 0) return;
        if (r.Node is null && Directory.Exists(r.Path)) return; // ligne « Fichiers » : rien à supprimer d'un bloc
        if (r.Path.Length <= 3) return;
        if (System.Windows.MessageBox.Show($"Envoyer à la corbeille ?\n\n{r.Path}\n({r.SizeText})", "ToolHub", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        var ok = await Task.Run(() => Native.SendToRecycleBin([r.Path]));
        if (!ok && (File.Exists(r.Path) || Directory.Exists(r.Path)))
        {
            System.Windows.MessageBox.Show("Suppression impossible (fichier en cours d'utilisation ou protégé).", "ToolHub", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        // Met à jour l'arbre sans tout réanalyser.
        if (r.Node is { } node)
        {
            for (var p = node.Parent; p is not null; p = p.Parent) { p.Size -= node.Size; p.TotalFiles -= node.TotalFiles; }
            node.Parent?.Children.Remove(node);
        }
        if (_result is not null)
        {
            var bf = _result.LargestFiles.FirstOrDefault(f => f.Path == r.Path);
            if (bf is not null) _result.LargestFiles.Remove(bf);
        }
        if (_current is not null) ShowNode(_current);
        Map.Node = null; Map.Node = _current;
        ShowBottomLists();
    }
}
