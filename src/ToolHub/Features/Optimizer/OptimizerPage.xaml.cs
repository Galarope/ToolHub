using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Win32;
using ToolHub.Core;
using ToolHub.Features.Capture;

namespace ToolHub.Features.Optimizer;

public sealed partial class OptimizeItem : ObservableObject
{
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Name))] private string _path = "";
    public string Name => System.IO.Path.GetFileName(Path);
    [ObservableProperty] private BitmapSource? _thumb;
    [ObservableProperty] private string _beforeText = "";
    [ObservableProperty] private string _afterText = "";
    [ObservableProperty] private string _gainText = "";
    [ObservableProperty] private string _note = "";
}

public sealed record SizeChoice(int Px, string Label);

public partial class OptimizerPage : UserControl, IFileDropTarget
{
    private readonly ObservableCollection<OptimizeItem> _items = [];
    public OptimizerSettings S => App.Settings.Optimizer;
    public List<SizeChoice> SizeChoices { get; } =
        [new(0, "Taille d'origine"), new(3840, "3840 px (4K)"), new(2560, "2560 px"), new(1920, "1920 px (Full HD)"), new(1280, "1280 px"), new(800, "800 px")];

    public OptimizerPage()
    {
        InitializeComponent();
        DataContext = this;
        FileList.ItemsSource = _items;
        _items.CollectionChanged += (_, _) => DropHint.Visibility = _items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    public void OnFilesDropped(string[] paths) => AddPaths(paths);

    /// <summary>Depuis le menu clic droit : la liste devient la sélection de l'Explorateur.</summary>
    public void LoadFromShell(IEnumerable<string> paths)
    {
        if (RunBtn.IsEnabled) { _items.Clear(); StatusText.Text = ""; }
        AddPaths(paths);
    }

    private async void AddPaths(IEnumerable<string> paths)
    {
        var added = new List<OptimizeItem>();
        foreach (var p in paths)
        {
            if (Directory.Exists(p))
            {
                AddPaths(Directory.EnumerateFiles(p).Where(IsSupported));
                continue;
            }
            if (!IsSupported(p) || _items.Any(i => i.Path.Equals(p, StringComparison.OrdinalIgnoreCase))) continue;
            var item = new OptimizeItem { Path = p, BeforeText = Format.Bytes(new FileInfo(p).Length) };
            _items.Add(item);
            added.Add(item);
        }
        foreach (var item in added)
            item.Thumb = await Task.Run(() => { try { return ImageUtil.Load(item.Path, 72); } catch { return null; } });
    }

    private static bool IsSupported(string p) => ImageOptimizer.Supported.Contains(Path.GetExtension(p).ToLowerInvariant());

    private void OnAdd(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Multiselect = true, Filter = "Images|*.jpg;*.jpeg;*.jfif;*.png;*.webp;*.bmp;*.tif;*.tiff;*.gif" };
        if (dlg.ShowDialog() == true) AddPaths(dlg.FileNames);
    }

    private void OnClear(object sender, RoutedEventArgs e) { _items.Clear(); StatusText.Text = ""; }

    private void OnRemove(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is OptimizeItem i) _items.Remove(i);
    }

    private void OnEdit(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is OptimizeItem i) CaptureService.OpenEditor(i.Path);
    }

    private void OnEditSelected(object sender, MouseButtonEventArgs e)
    {
        if (FileList.SelectedItem is OptimizeItem i) CaptureService.OpenEditor(i.Path);
    }

    private async void OnOptimize(object sender, RoutedEventArgs e)
    {
        if (_items.Count == 0) { StatusText.Text = "Ajoutez d'abord des images."; return; }
        if (S.Overwrite && System.Windows.MessageBox.Show("Les originaux seront remplacés par les versions optimisées. Continuer ?", "ToolHub",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        RunBtn.IsEnabled = false;
        long saved = 0; int done = 0;
        try
        {
            foreach (var item in _items.ToList())
            {
                StatusText.Text = $"Optimisation de {item.Name}…";
                try
                {
                    var settings = S;
                    var r = await Task.Run(() => ImageOptimizer.Optimize(item.Path, settings));
                    item.BeforeText = Format.Bytes(r.Before);
                    item.AfterText = Format.Bytes(r.After);
                    item.Note = r.Kept ? (r.Output != item.Path ? "→ " + Path.GetFileName(r.Output) : "") : r.Note;
                    item.GainText = r.Before > 0 && r.After < r.Before ? $"−{100.0 * (r.Before - r.After) / r.Before:0} %" : "";
                    if (r.Kept)
                    {
                        saved += Math.Max(0, r.Before - r.After);
                        done++;
                        if (S.Overwrite) item.Path = r.Output;
                    }
                }
                catch (Exception ex)
                {
                    item.Note = "Erreur : " + ex.Message;
                    Log.Error("Optimisation de " + item.Path, ex);
                }
            }
            App.Stats.Add(StatKeys.ImagesOptimized, done);
            App.Stats.Add(StatKeys.OptimizerBytesSaved, saved);
            StatusText.Text = $"{done} image(s) optimisée(s), {Format.Bytes(saved)} économisés.";
        }
        finally { RunBtn.IsEnabled = true; }
    }
}
