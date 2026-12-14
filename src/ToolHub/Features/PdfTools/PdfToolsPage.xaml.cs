using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using ToolHub.Core;

namespace ToolHub.Features.PdfTools;

public partial class PdfToolsPage : UserControl, IFileDropTarget
{
    private const string DragFormat = "ToolHub.PdfPages";
    private static readonly Brush[] SourceBrushes = new[] { "#4C9AFF", "#F5A623", "#5FBF3A", "#E5484D", "#9B5DE5", "#2EC4B6", "#F15BB5", "#8D6E63" }
        .Select(h => { var b = (Brush)new BrushConverter().ConvertFromString(h)!; b.Freeze(); return b; }).ToArray();

    public PdfToolsSettings S => App.Settings.PdfTools;
    public ObservableCollection<PdfPageItem> Items { get; } = [];

    private readonly List<string> _sources = [];
    private CancellationTokenSource _renderCts = new();
    private string? _lastResult;
    private bool _busy;

    public PdfToolsPage()
    {
        InitializeComponent();
        DataContext = this;
        Pages.ItemsSource = Items;
        Items.CollectionChanged += (_, _) => Renumber();
        Renumber();
    }

    // ---------- Ajout ----------
    public void OnFilesDropped(string[] paths) => _ = AddFilesAsync(paths);

    /// <summary>Depuis le menu clic droit : les PDF choisis remplacent le contenu.</summary>
    public void LoadFromShell(IEnumerable<string> paths)
    {
        if (_busy) return;
        Clear();
        _ = AddFilesAsync(paths);
    }

    private void OnAdd(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Multiselect = true, Filter = "Documents PDF|*.pdf" };
        if (dlg.ShowDialog() == true) _ = AddFilesAsync(dlg.FileNames);
    }

    public async Task AddFilesAsync(IEnumerable<string> paths)
    {
        var files = paths.SelectMany(p => Directory.Exists(p) ? Directory.EnumerateFiles(p, "*.pdf") : [p])
            .Where(p => Path.GetExtension(p).Equals(".pdf", StringComparison.OrdinalIgnoreCase) && File.Exists(p)).ToList();
        if (files.Count == 0) { SetStatus("Seuls les fichiers PDF sont acceptés ici."); return; }
        var errors = new List<string>();
        var added = new List<PdfPageItem>();
        foreach (var f in files)
        {
            if (CloudFiles.IsCloudPath(f)) { errors.Add($"{Path.GetFileName(f)} : fichier en ligne (Google Drive…), rendez-le disponible hors connexion d'abord."); continue; }
            int count;
            try { count = await Task.Run(() => PdfEngine.PageCount(f)); }
            catch (Exception ex) { errors.Add(ex.Message); continue; }
            if (!_sources.Contains(f, StringComparer.OrdinalIgnoreCase)) _sources.Add(f);
            int srcNo = _sources.FindIndex(s => s.Equals(f, StringComparison.OrdinalIgnoreCase));
            for (int i = 0; i < count; i++)
            {
                var item = new PdfPageItem { Source = f, Index = i, SourceNumber = srcNo + 1, SourceBrush = SourceBrushes[srcNo % SourceBrushes.Length] };
                Items.Add(item);
                added.Add(item);
            }
        }
        SetStatus(errors.Count > 0 ? string.Join("\n", errors) : "");
        if (added.Count > 0) await RenderThumbnailsAsync(added, _renderCts.Token);
    }

    private static async Task RenderThumbnailsAsync(List<PdfPageItem> items, CancellationToken ct)
    {
        foreach (var group in items.GroupBy(i => i.Source))
        {
            Windows.Data.Pdf.PdfDocument doc;
            try { doc = await PdfThumbnails.LoadAsync(group.Key); }
            catch (Exception ex) { Log.Warn($"Miniatures PDF impossibles ({Path.GetFileName(group.Key)}) : {ex.Message}"); continue; }
            foreach (var item in group)
            {
                if (ct.IsCancellationRequested) return;
                try { item.Thumbnail = await PdfThumbnails.RenderAsync(doc, item.Index, 240); }
                catch (Exception ex) { Log.Warn($"Miniature page {item.Index + 1} : {ex.Message}"); }
            }
        }
    }

    private void OnClear(object sender, RoutedEventArgs e) => Clear();

    private void Clear()
    {
        _renderCts.Cancel();
        _renderCts = new CancellationTokenSource();
        Items.Clear();
        _sources.Clear();
        SetStatus("");
    }

    private void Renumber()
    {
        for (int i = 0; i < Items.Count; i++) Items[i].Position = i + 1;
        EmptyHint.Visibility = Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        int docs = Items.Select(i => i.Source).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        CountText.Text = Items.Count == 0 ? "" : $"{Items.Count} page(s)" + (docs > 1 ? $" de {docs} PDF" : "");
        UpdateButtons();
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateButtons();

    private void UpdateButtons()
    {
        bool sel = Pages.SelectedItems.Count > 0 && !_busy;
        RotLeftBtn.IsEnabled = RotRightBtn.IsEnabled = DeleteBtn.IsEnabled = MoveLeftBtn.IsEnabled = MoveRightBtn.IsEnabled = ExtractBtn.IsEnabled = sel;
        SaveBtn.IsEnabled = SplitBtn.IsEnabled = Items.Count > 0 && !_busy;
    }

    // ---------- Pages ----------
    private List<PdfPageItem> Selected() => Pages.SelectedItems.Cast<PdfPageItem>().OrderBy(i => Items.IndexOf(i)).ToList();

    private void Rotate(int delta)
    {
        foreach (var i in Selected()) i.Rotation = ((i.Rotation + delta) % 360 + 360) % 360;
    }

    private void OnRotateLeft(object sender, RoutedEventArgs e) => Rotate(-90);
    private void OnRotateRight(object sender, RoutedEventArgs e) => Rotate(90);
    private void OnSelectAll(object sender, RoutedEventArgs e) => Pages.SelectAll();

    private void OnDelete(object sender, RoutedEventArgs e) => DeleteSelected();

    private void DeleteSelected()
    {
        var sel = Selected();
        if (sel.Count == 0) return;
        int first = Items.IndexOf(sel[0]);
        foreach (var i in sel) Items.Remove(i);
        if (Items.Count > 0) Pages.SelectedIndex = Math.Min(first, Items.Count - 1);
    }

    private void OnMoveLeft(object sender, RoutedEventArgs e) => MoveSelection(-1);
    private void OnMoveRight(object sender, RoutedEventArgs e) => MoveSelection(1);

    private void MoveSelection(int delta)
    {
        var sel = Selected();
        if (sel.Count == 0) return;
        int target = Items.IndexOf(delta < 0 ? sel[0] : sel[^1]) + delta;
        if (target < 0 || target >= Items.Count) return;
        int insertAt = delta < 0 ? Items.IndexOf(sel[0]) - 1 : Items.IndexOf(sel[0]) + 1;
        MoveItems(sel, insertAt, afterRemoval: true);
    }

    /// <summary>Déplace les éléments vers <paramref name="index"/> (position comptée après les avoir retirés si <paramref name="afterRemoval"/>).</summary>
    private void MoveItems(List<PdfPageItem> moving, int index, bool afterRemoval)
    {
        if (!afterRemoval) index -= moving.Count(m => Items.IndexOf(m) < index);
        foreach (var m in moving) Items.Remove(m);
        index = Math.Clamp(index, 0, Items.Count);
        for (int k = 0; k < moving.Count; k++) Items.Insert(index + k, moving[k]);
        Pages.SelectedItems.Clear();
        foreach (var m in moving) Pages.SelectedItems.Add(m);
        Pages.ScrollIntoView(moving[0]);
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.OriginalSource is TextBox || Keyboard.FocusedElement is TextBox) return;
        var mods = Keyboard.Modifiers;
        switch (e.Key)
        {
            case Key.Delete when Pages.SelectedItems.Count > 0: DeleteSelected(); e.Handled = true; break;
            case Key.R when mods == ModifierKeys.None: Rotate(90); e.Handled = true; break;
            case Key.R when mods == ModifierKeys.Shift: Rotate(-90); e.Handled = true; break;
            case Key.Left when mods == ModifierKeys.Control: MoveSelection(-1); e.Handled = true; break;
            case Key.Right when mods == ModifierKeys.Control: MoveSelection(1); e.Handled = true; break;
        }
    }

    // ---------- Glisser-déposer pour réordonner ----------
    private Point _downPoint;
    private PdfPageItem? _downItem;
    private bool _selectOnlyOnUp;

    private PdfPageItem? ItemAt(DependencyObject? d) =>
        d is not null && ItemsControl.ContainerFromElement(Pages, d) is ListBoxItem { DataContext: PdfPageItem p } ? p : null;

    private void OnPagesMouseDown(object sender, MouseButtonEventArgs e)
    {
        _downPoint = e.GetPosition(Pages);
        _downItem = ItemAt(e.OriginalSource as DependencyObject);
        _selectOnlyOnUp = false;
        // Clic sur une page déjà sélectionnée : on garde la sélection pour pouvoir la faire glisser en bloc.
        if (_downItem is not null && Pages.SelectedItems.Contains(_downItem) && Keyboard.Modifiers == ModifierKeys.None && Pages.SelectedItems.Count > 1)
        {
            _selectOnlyOnUp = true;
            e.Handled = true;
            Pages.Focus();
            Pages.PreviewMouseLeftButtonUp += OnPagesMouseUpOnce;
        }
    }

    private void OnPagesMouseUpOnce(object sender, MouseButtonEventArgs e)
    {
        Pages.PreviewMouseLeftButtonUp -= OnPagesMouseUpOnce;
        if (_selectOnlyOnUp && _downItem is not null) { Pages.SelectedItems.Clear(); Pages.SelectedItem = _downItem; }
        _selectOnlyOnUp = false;
    }

    private void OnPagesMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _downItem is null || _busy) return;
        var p = e.GetPosition(Pages);
        if (Math.Abs(p.X - _downPoint.X) < SystemParameters.MinimumHorizontalDragDistance * 2 &&
            Math.Abs(p.Y - _downPoint.Y) < SystemParameters.MinimumVerticalDragDistance * 2) return;
        if (!Pages.SelectedItems.Contains(_downItem)) { Pages.SelectedItems.Clear(); Pages.SelectedItem = _downItem; }
        _selectOnlyOnUp = false;
        Pages.PreviewMouseLeftButtonUp -= OnPagesMouseUpOnce;
        var moving = Selected();
        _downItem = null;
        try { DragDrop.DoDragDrop(Pages, new DataObject(DragFormat, moving), DragDropEffects.Move); }
        finally { DropMarker.Visibility = Visibility.Collapsed; }
    }

    /// <summary>Position d'insertion sous la souris (avant l'élément visé, ou après s'il est dans sa moitié droite).</summary>
    private int InsertionIndex(DragEventArgs e, out Rect marker)
    {
        marker = Rect.Empty;
        var hit = Pages.InputHitTest(e.GetPosition(Pages)) as DependencyObject;
        var item = ItemAt(hit);
        if (item is null || Pages.ItemContainerGenerator.ContainerFromItem(item) is not ListBoxItem c) return Items.Count;
        var pos = e.GetPosition(c);
        bool after = pos.X > c.ActualWidth / 2;
        var host = (FrameworkElement)DropMarker.Parent;
        var topLeft = c.TranslatePoint(new Point(after ? c.ActualWidth : 0, 0), host);
        marker = new Rect(topLeft.X - 2, topLeft.Y + 6, 3, Math.Max(10, c.ActualHeight - 12));
        return Items.IndexOf(item) + (after ? 1 : 0);
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DragFormat))
        {
            e.Effects = DragDropEffects.Move;
            InsertionIndex(e, out var r);
            if (r.IsEmpty) DropMarker.Visibility = Visibility.Collapsed;
            else
            {
                DropMarker.Margin = new Thickness(r.X, r.Y, 0, 0);
                DropMarker.Height = r.Height;
                DropMarker.Visibility = Visibility.Visible;
            }
        }
        else e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        DropMarker.Visibility = Visibility.Collapsed;
        if (e.Data.GetData(DragFormat) is List<PdfPageItem> moving && moving.Count > 0)
        {
            MoveItems(moving, InsertionIndex(e, out _), afterRemoval: false);
            e.Handled = true;
        }
        else if (e.Data.GetData(DataFormats.FileDrop) is string[] files)
        {
            _ = AddFilesAsync(files);
            e.Handled = true;
        }
    }

    // ---------- Enregistrement ----------
    private string BaseName => Items.Count > 0 ? Path.GetFileNameWithoutExtension(Items[0].Source) : "document";
    private string BaseFolder => Items.Count > 0 ? Path.GetDirectoryName(Items[0].Source)! : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);

    private string? AskOutput(string suggested)
    {
        var dlg = new SaveFileDialog
        {
            Filter = "Document PDF|*.pdf",
            InitialDirectory = BaseFolder,
            FileName = Path.GetFileName(Format.UniquePath(Path.Combine(BaseFolder, suggested))),
            OverwritePrompt = true,
        };
        return dlg.ShowDialog() == true ? dlg.FileName : null;
    }

    private async void OnSave(object sender, RoutedEventArgs e)
    {
        if (Items.Count == 0) return;
        var output = AskOutput(BaseName + "_modifié.pdf");
        if (output is null) return;
        await WriteAsync(Items.Select(i => i.ToRef()).ToList(), output);
    }

    private async void OnExtract(object sender, RoutedEventArgs e)
    {
        var sel = Selected();
        if (sel.Count == 0) return;
        var output = AskOutput(BaseName + "_extrait.pdf");
        if (output is null) return;
        await WriteAsync(sel.Select(i => i.ToRef()).ToList(), output);
    }

    private async Task WriteAsync(List<PageRef> pages, string output)
    {
        var quality = S.ImageQuality;
        await RunBusyAsync("Enregistrement…", async () =>
        {
            var r = await Task.Run(() => PdfEngine.Build(pages, output, quality));
            App.Stats.Add(StatKeys.PdfEdits);
            ShowResult(output, $"Enregistré : {Path.GetFileName(output)} ({pages.Count} page(s), {Format.Bytes(new FileInfo(output).Length)})" + CompressionNote(r) + ".");
        });
    }

    private async void OnSplit(object sender, RoutedEventArgs e)
    {
        if (Items.Count == 0) return;
        List<List<int>> groups;
        try { groups = PdfEngine.SplitGroups(Items.Count, S.SplitMode, S.SplitGroup, S.SplitRanges); }
        catch (FormatException ex) { SetStatus(ex.Message); return; }
        if (groups.Count > 100 && System.Windows.MessageBox.Show($"Créer {groups.Count} fichiers PDF ?", "ToolHub", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        var pages = Items.Select(i => i.ToRef()).ToList();
        string folder = BaseFolder, name = BaseName;
        var mode = S.SplitMode;
        var quality = S.ImageQuality;
        await RunBusyAsync("Découpage…", async () =>
        {
            var created = await Task.Run(() =>
            {
                var list = new List<string>();
                int digits = pages.Count.ToString().Length;
                for (int g = 0; g < groups.Count; g++)
                {
                    var idx = groups[g];
                    string suffix = mode == PdfSplitMode.UneParPage
                        ? $"_page{(idx[0] + 1).ToString().PadLeft(digits, '0')}"
                        : idx.Count == 1 ? $"_page{idx[0] + 1}" : $"_pages{idx[0] + 1}-{idx[^1] + 1}";
                    var path = Format.UniquePath(Path.Combine(folder, name + suffix + ".pdf"));
                    PdfEngine.Build(idx.Select(i => pages[i]).ToList(), path, quality);
                    list.Add(path);
                }
                return list;
            });
            App.Stats.Add(StatKeys.PdfEdits);
            ShowResult(created[0], $"{created.Count} fichier(s) créé(s) dans {folder}.");
            OpenResultBtn.Visibility = created.Count == 1 ? Visibility.Visible : Visibility.Collapsed;
        });
    }

    private static string CompressionNote(ImageCompression? r) =>
        r is null || r.Recompressed == 0 ? (r is null ? "" : " ; aucune image à réduire")
        : $" ; {r.Recompressed} image(s) réduite(s), {Format.Bytes(r.BytesBefore - r.BytesAfter)} gagnés";

    private async Task RunBusyAsync(string message, Func<Task> work)
    {
        _busy = true;
        UpdateButtons();
        Busy.Visibility = Visibility.Visible;
        OpenResultBtn.Visibility = ShowResultBtn.Visibility = Visibility.Collapsed;
        StatusText.Text = message;
        try { await work(); }
        catch (Exception ex)
        {
            Log.Error("Outils PDF", ex);
            SetStatus("Échec : " + (ex is InvalidOperationException or IOException or UnauthorizedAccessException ? ex.Message : ex.GetType().Name + " : " + ex.Message));
        }
        finally
        {
            _busy = false;
            Busy.Visibility = Visibility.Collapsed;
            UpdateButtons();
        }
    }

    private void ShowResult(string path, string message)
    {
        _lastResult = path;
        StatusText.Text = "✓ " + message;
        OpenResultBtn.Visibility = ShowResultBtn.Visibility = Visibility.Visible;
    }

    private void SetStatus(string text)
    {
        StatusText.Text = text;
        OpenResultBtn.Visibility = ShowResultBtn.Visibility = Visibility.Collapsed;
    }

    private void OnOpenResult(object sender, RoutedEventArgs e) { if (_lastResult is not null) ShellUtil.OpenFile(_lastResult); }
    private void OnShowResult(object sender, RoutedEventArgs e) { if (_lastResult is not null) ShellUtil.ShowInFolder(_lastResult); }
}
