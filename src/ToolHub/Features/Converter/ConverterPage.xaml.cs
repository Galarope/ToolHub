using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Win32;
using ToolHub.Core;
using Wpf.Ui.Controls;

namespace ToolHub.Features.Converter;

public sealed partial class FileJob : ObservableObject
{
    public required string Path { get; init; }
    public string Name => System.IO.Path.GetFileName(Path);
    public SymbolRegular Icon => ConversionEngine.IsPdf(Path) ? SymbolRegular.DocumentPdf24 : SymbolRegular.Image24;
    public string SizeText => File.Exists(Path) ? Format.Bytes(new FileInfo(Path).Length) : "";
    [ObservableProperty] private string _status = "";
}

public sealed record TargetChoice(TargetFormat Format, string Label);

public partial class ConverterPage : UserControl, IFileDropTarget
{
    private readonly ObservableCollection<FileJob> _files = [];
    public ConverterSettings S => App.Settings.Converter;
    public int Quality { get => S.Quality; set => S.Quality = value; }
    public int PdfDpi { get => S.PdfDpi; set => S.PdfDpi = value; }
    public bool PdfA4 { get => S.PdfA4; set => S.PdfA4 = value; }
    public int[] DpiChoices { get; } = [72, 96, 150, 200, 300, 600];

    private static readonly List<TargetChoice> Targets =
    [
        new(TargetFormat.Png, "PNG (sans perte)"),
        new(TargetFormat.Jpg, "JPG"),
        new(TargetFormat.WebP, "WebP"),
        new(TargetFormat.Bmp, "BMP"),
        new(TargetFormat.Gif, "GIF"),
        new(TargetFormat.Tiff, "TIFF"),
        new(TargetFormat.Ico, "ICO (icône multi-tailles)"),
        new(TargetFormat.PdfSingle, "PDF : toutes les images dans un seul PDF"),
        new(TargetFormat.PdfMultiple, "PDF : un PDF par image"),
        new(TargetFormat.PdfMerge, "PDF : fusionner les PDF"),
    ];

    public ConverterPage()
    {
        InitializeComponent();
        DataContext = this;
        FileList.ItemsSource = _files;
        TargetBox.ItemsSource = Targets;
        TargetBox.SelectedIndex = 0;
        _files.CollectionChanged += (_, _) => DropHint.Visibility = _files.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateOutput();
    }

    private TargetFormat Target => (TargetBox.SelectedItem as TargetChoice)?.Format ?? TargetFormat.Png;

    private void OnTargetChanged(object sender, SelectionChangedEventArgs e)
    {
        var t = Target;
        QualityPanel.Visibility = t is TargetFormat.Jpg or TargetFormat.WebP ? Visibility.Visible : Visibility.Collapsed;
        A4Panel.Visibility = t is TargetFormat.PdfSingle or TargetFormat.PdfMultiple ? Visibility.Visible : Visibility.Collapsed;
        DpiPanel.Visibility = t is TargetFormat.PdfSingle or TargetFormat.PdfMultiple or TargetFormat.PdfMerge ? Visibility.Collapsed : Visibility.Visible;
    }

    public void OnFilesDropped(string[] paths) => AddPaths(paths);

    /// <summary>Depuis le menu clic droit : la liste devient la sélection de l'Explorateur.</summary>
    public void LoadFromShell(IEnumerable<string> paths, TargetFormat? target)
    {
        if (!ConvertBtn.IsEnabled) { AddPaths(paths); return; } // conversion en cours : on ajoute à la suite
        _files.Clear();
        StatusText.Text = "";
        AddPaths(paths);
        if (target is { } t) TargetBox.SelectedItem = Targets.First(x => x.Format == t);
        else
        {
            // Cible restée d'une conversion précédente et inutilisable ici : on revient à PNG.
            bool allPdf = _files.Count > 0 && _files.All(f => ConversionEngine.IsPdf(f.Path));
            bool anyPdf = _files.Any(f => ConversionEngine.IsPdf(f.Path));
            if ((allPdf && Target is TargetFormat.PdfSingle or TargetFormat.PdfMultiple) || (!anyPdf && Target == TargetFormat.PdfMerge))
                TargetBox.SelectedIndex = 0;
        }
        if (_files.Count == 0) StatusText.Text = "Aucune image ni PDF dans la sélection.";
    }

    private void AddPaths(IEnumerable<string> paths)
    {
        foreach (var p in paths)
        {
            if (Directory.Exists(p))
            {
                AddPaths(Directory.EnumerateFiles(p).Where(f => ConversionEngine.IsImage(f) || ConversionEngine.IsPdf(f)).OrderBy(f => f));
                continue;
            }
            if ((ConversionEngine.IsImage(p) || ConversionEngine.IsPdf(p)) && _files.All(f => !f.Path.Equals(p, StringComparison.OrdinalIgnoreCase)))
                _files.Add(new FileJob { Path = p });
        }
    }

    private void OnAdd(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Multiselect = true,
            Filter = "Images et PDF|*.png;*.jpg;*.jpeg;*.jfif;*.webp;*.bmp;*.gif;*.tif;*.tiff;*.tga;*.ico;*.heic;*.heif;*.avif;*.pdf|Tous les fichiers|*.*",
        };
        if (dlg.ShowDialog() == true) AddPaths(dlg.FileNames);
    }

    private void OnClear(object sender, RoutedEventArgs e) { _files.Clear(); StatusText.Text = ""; }

    private static FileJob? JobOf(object s) => (s as FrameworkElement)?.DataContext as FileJob;
    private void OnRemove(object s, RoutedEventArgs e) { if (JobOf(s) is { } j) _files.Remove(j); }
    private void OnUp(object s, RoutedEventArgs e) => Move(JobOf(s), -1);
    private void OnDown(object s, RoutedEventArgs e) => Move(JobOf(s), 1);

    private void Move(FileJob? j, int d)
    {
        if (j is null) return;
        int i = _files.IndexOf(j), k = i + d;
        if (i >= 0 && k >= 0 && k < _files.Count) _files.Move(i, k);
    }

    private void UpdateOutput() => OutputText.Text = string.IsNullOrEmpty(S.OutputFolder) ? "À côté des fichiers d'origine" : S.OutputFolder;

    private void OnPickOutput(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog();
        if (dlg.ShowDialog() == true) { S.OutputFolder = dlg.FolderName; UpdateOutput(); }
    }

    private void OnResetOutput(object sender, RoutedEventArgs e) { S.OutputFolder = ""; UpdateOutput(); }

    private string OutDir(string input)
    {
        var d = string.IsNullOrEmpty(S.OutputFolder) ? Path.GetDirectoryName(input)! : S.OutputFolder;
        Directory.CreateDirectory(d);
        return d;
    }

    private async void OnConvert(object sender, RoutedEventArgs e)
    {
        if (_files.Count == 0) { StatusText.Text = "Ajoutez d'abord des fichiers."; return; }
        var target = Target;
        int quality = S.Quality, dpi = S.PdfDpi;
        bool a4 = S.PdfA4;
        ConvertBtn.IsEnabled = false;
        int ok = 0, failed = 0;
        string? lastOutput = null;
        try
        {
            if (target is TargetFormat.PdfSingle or TargetFormat.PdfMerge)
            {
                var inputs = _files.Where(f => target == TargetFormat.PdfMerge ? ConversionEngine.IsPdf(f.Path) : ConversionEngine.IsImage(f.Path)).ToList();
                if (inputs.Count == 0) { StatusText.Text = target == TargetFormat.PdfMerge ? "Ajoutez des fichiers PDF." : "Ajoutez des images."; return; }
                var dlg = new SaveFileDialog
                {
                    Filter = "PDF|*.pdf",
                    InitialDirectory = OutDir(inputs[0].Path),
                    FileName = Path.GetFileNameWithoutExtension(inputs[0].Path) + (target == TargetFormat.PdfMerge ? "_fusion.pdf" : ".pdf"),
                };
                if (dlg.ShowDialog() != true) return;
                StatusText.Text = "Création du PDF…";
                var paths = inputs.Select(i => i.Path).ToList();
                await Task.Run(() =>
                {
                    if (target == TargetFormat.PdfMerge) ConversionEngine.MergePdfs(paths, dlg.FileName);
                    else ConversionEngine.ImagesToPdf(paths, dlg.FileName, a4);
                });
                foreach (var i in inputs) i.Status = "Ajouté au PDF";
                ok = inputs.Count;
                lastOutput = dlg.FileName;
            }
            else
            {
                foreach (var job in _files.ToList())
                {
                    StatusText.Text = $"Conversion de {job.Name}…";
                    try
                    {
                        if (ConversionEngine.IsPdf(job.Path))
                        {
                            if (target == TargetFormat.PdfMultiple) { job.Status = "Déjà un PDF"; continue; }
                            var created = await ConversionEngine.PdfToImagesAsync(job.Path, OutDir(job.Path), target, quality, dpi, CancellationToken.None);
                            job.Status = $"✓ {created.Count} page(s) exportée(s)";
                            lastOutput = created.LastOrDefault();
                        }
                        else
                        {
                            var ext = ConversionEngine.Extension(target);
                            var output = Format.UniquePath(Path.Combine(OutDir(job.Path), Path.GetFileNameWithoutExtension(job.Path) + ext));
                            if (target == TargetFormat.PdfMultiple) await Task.Run(() => ConversionEngine.ImagesToPdf([job.Path], output, a4));
                            else await Task.Run(() => ConversionEngine.ConvertImage(job.Path, output, target, quality));
                            job.Status = $"✓ {Path.GetFileName(output)} ({Format.Bytes(new FileInfo(output).Length)})";
                            lastOutput = output;
                        }
                        ok++;
                    }
                    catch (Exception ex)
                    {
                        failed++;
                        job.Status = "✗ " + ex.Message;
                        Log.Error("Conversion de " + job.Path, ex);
                    }
                }
            }
            App.Stats.Add(StatKeys.Conversions, ok);
            StatusText.Text = $"{ok} fichier(s) converti(s)" + (failed > 0 ? $", {failed} en échec." : ".");
            if (lastOutput is not null)
                App.Tray.Notify("Conversion terminée", StatusText.Text + " Cliquez pour ouvrir le dossier.", () => Process.Start("explorer.exe", $"/select,\"{lastOutput}\""));
        }
        catch (Exception ex)
        {
            StatusText.Text = "Erreur : " + ex.Message;
            Log.Error("Conversion", ex);
        }
        finally { ConvertBtn.IsEnabled = true; }
    }
}
