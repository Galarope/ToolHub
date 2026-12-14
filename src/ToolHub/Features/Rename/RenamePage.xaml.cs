using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Win32;
using ToolHub.Core;

namespace ToolHub.Features.Rename;

public sealed record TokenChoice(string Token, string Label);
public sealed record DigitChoice(int Value, string Label);

public partial class RenamePage : UserControl, IFileDropTarget
{
    public RenameSettings S => App.Settings.Rename;
    public List<TokenChoice> Tokens { get; } = RenameEngine.Tokens.Select(t => new TokenChoice(t.Token, t.Label)).ToList();
    public List<DigitChoice> DigitChoices { get; } =
        [new(0, "Auto"), new(1, "1"), new(2, "01"), new(3, "001"), new(4, "0001"), new(5, "00001")];
    public List<string> DateChoices { get; } = RenameEngine.DateFormatLabels.ToList();

    private readonly ObservableCollection<RenameItem> _items = [];
    private readonly DispatcherTimer _recompute = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private int _order;
    private bool _busy;
    private List<RenameMove>? _undo;
    private CancellationTokenSource? _datesCts;

    public RenamePage()
    {
        InitializeComponent();
        DataContext = this;
        FileList.ItemsSource = _items;
        _recompute.Tick += (_, _) => { _recompute.Stop(); Recompute(); };
        PropertyChangedEventHandler h = (_, _) => Dispatcher.BeginInvoke(ScheduleRecompute);
        S.PropertyChanged += h;
        Unloaded += (_, _) => _datesCts?.Cancel();
        UpdateState();
    }

    // ---------- Fichiers ----------
    public void OnFilesDropped(string[] paths) => AddPaths(paths);

    /// <summary>Depuis le menu clic droit : la liste devient la sélection de l'Explorateur.</summary>
    public void LoadFromShell(IEnumerable<string> paths)
    {
        if (_busy) return;
        _items.Clear();
        _undo = null;
        StatusText.Text = "";
        AddPaths(paths);
    }

    private void AddPaths(IEnumerable<string> paths)
    {
        if (_busy) return;
        var known = new HashSet<string>(_items.Select(i => i.Path), StringComparer.OrdinalIgnoreCase);
        int skipped = 0;
        foreach (var p in paths)
        {
            IEnumerable<string> files;
            try
            {
                // Dossier : ses fichiers (sans les sous-dossiers ni les fichiers cachés ou système).
                files = Directory.Exists(p)
                    ? new DirectoryInfo(p).EnumerateFiles().Where(f => (f.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0).Select(f => f.FullName)
                    : File.Exists(p) ? [p] : [];
                foreach (var f in files)
                {
                    if (!known.Add(Path.GetFullPath(f))) continue;
                    try { _items.Add(new RenameItem(f, _order++)); } catch { skipped++; }
                }
            }
            catch (Exception ex) { Log.Error("Ajout au renommage : " + p, ex); skipped++; }
        }
        if (skipped > 0) StatusText.Text = $"{skipped} élément(s) illisible(s) ignoré(s).";
        Recompute();
    }

    private void OnAddFiles(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Multiselect = true, Filter = "Tous les fichiers|*.*" };
        if (dlg.ShowDialog() == true) AddPaths(dlg.FileNames);
    }

    private void OnAddFolder(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Multiselect = true };
        if (dlg.ShowDialog() == true) AddPaths(dlg.FolderNames);
    }

    private void OnClear(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        _datesCts?.Cancel();
        _items.Clear();
        _undo = null;
        StatusText.Text = "";
        Recompute();
    }

    private void OnRemove(object sender, RoutedEventArgs e)
    {
        if (_busy || (sender as FrameworkElement)?.DataContext is not RenameItem it) return;
        _items.Remove(it);
        Recompute();
    }

    private void OnInsertToken(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not string token) return;
        TemplateBox.Focus();
        // Remplace le texte sélectionné, ou insère au curseur.
        int at = TemplateBox.SelectionStart;
        var text = TemplateBox.Text ?? "";
        TemplateBox.Text = text[..at] + token + text[(at + TemplateBox.SelectionLength)..];
        TemplateBox.SelectionStart = at + token.Length;
        TemplateBox.SelectionLength = 0;
    }

    // ---------- Dates de prise de vue (lues seulement si le modèle ou le tri en ont besoin) ----------
    private bool _loadingDates;

    private async void LoadDatesIfNeeded()
    {
        if (_loadingDates || !RenameEngine.UsesDate(S)) return;
        var todo = _items.Where(i => !i.TakenLoaded).ToList();
        if (todo.Count == 0) return;
        _loadingDates = true;
        var cts = _datesCts = new CancellationTokenSource();
        StatusText.Text = $"Lecture des dates de prise de vue ({todo.Count} fichier(s))…";
        try { await Task.Run(() => RenameEngine.LoadDatesAsync(todo, cts.Token)); }
        catch (OperationCanceledException) { }
        finally { _loadingDates = false; }
        if (StatusText.Text.StartsWith("Lecture des dates")) StatusText.Text = "";
        // Fichiers ajoutés pendant la lecture : Recompute relance pour eux.
        if (!cts.IsCancellationRequested) Recompute();
    }

    // ---------- Aperçu ----------
    private void ScheduleRecompute()
    {
        if (StatusText.Text.StartsWith('✓')) StatusText.Text = ""; // les règles ont changé : le résultat précédent n'est plus d'actualité
        _recompute.Stop();
        _recompute.Start();
    }

    private void Recompute()
    {
        LoadDatesIfNeeded();
        var sorted = RenameEngine.Sorted(_items, S.Sort);
        if (!sorted.SequenceEqual(_items))
        {
            _items.Clear();
            foreach (var i in sorted) _items.Add(i);
        }
        RenameEngine.Compute(_items, S);
        UpdateState();
    }

    private void UpdateState()
    {
        int changed = _items.Count(i => i.Changed), errors = _items.Count(i => i.IsError);
        DropHint.Visibility = _items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        HeaderRow.Visibility = _items.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        RunBtn.Content = changed > 0 ? $"Renommer ({changed})" : "Renommer";
        RunBtn.IsEnabled = !_busy && changed > 0 && errors == 0;
        UndoBtn.Visibility = _undo is { Count: > 0 } ? Visibility.Visible : Visibility.Collapsed;
        UndoBtn.IsEnabled = !_busy;
        if (_busy || StatusText.Text.StartsWith("Lecture des dates")) return;
        if (_items.Count == 0) { if (_undo is null) StatusText.Text = ""; return; }
        if (errors > 0) StatusText.Text = $"{errors} nom(s) en erreur (en rouge) : corrigez les règles pour pouvoir renommer.";
        else if (!StatusText.Text.StartsWith('✓')) StatusText.Text = $"{_items.Count} fichier(s), {changed} à renommer.";
    }

    // ---------- Renommage ----------
    private async void OnRun(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        Recompute();
        var items = _items.ToList();
        if (items.Any(i => i.IsError) || !items.Any(i => i.Changed)) return;
        _busy = true;
        UpdateState();
        StatusText.Text = "Renommage…";
        try
        {
            var moves = await Task.Run(() => RenameEngine.Apply(items));
            _undo = moves;
            App.Stats.Add(StatKeys.FilesRenamed, moves.Count);
            StatusText.Text = $"✓ {moves.Count} fichier(s) renommé(s).";
            Log.Info($"Renommage en lot : {moves.Count} fichier(s)");
        }
        catch (Exception ex)
        {
            Log.Error("Renommage en lot", ex);
            StatusText.Text = "✗ " + ex.Message;
        }
        finally
        {
            _busy = false;
            Recompute();
        }
    }

    private async void OnUndo(object sender, RoutedEventArgs e)
    {
        if (_busy || _undo is not { Count: > 0 } moves) return;
        _busy = true;
        UpdateState();
        StatusText.Text = "Annulation…";
        try
        {
            await Task.Run(() => RenameEngine.Undo(moves));
            _undo = null;
            App.Stats.Add(StatKeys.FilesRenamed, -moves.Count);
            StatusText.Text = $"✓ Renommage annulé : {moves.Count} fichier(s) ont repris leur nom.";
        }
        catch (Exception ex)
        {
            Log.Error("Annulation du renommage", ex);
            StatusText.Text = "✗ " + ex.Message;
        }
        finally
        {
            _busy = false;
            Recompute();
        }
    }
}
