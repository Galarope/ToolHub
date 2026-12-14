using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using ToolHub.Core;

namespace ToolHub.Features.Cleaner;

public sealed partial class CleanItem : ObservableObject
{
    public required CleanCategory Category { get; init; }
    [ObservableProperty] private bool _isSelected;
    [ObservableProperty] private string _sizeText = "";

    partial void OnIsSelectedChanged(bool value)
    {
        var list = App.Settings.Cleaner.SelectedCategories;
        if (value && !list.Contains(Category.Id)) list.Add(Category.Id);
        else if (!value) list.Remove(Category.Id);
    }
}

public sealed record AutoChoice(int Days, string Label);

public sealed partial class CleanerViewModel : ObservableObject
{
    public CleanerSettings S => App.Settings.Cleaner;
    public ObservableCollection<CleanItem> Items { get; } = [];
    public List<AutoChoice> AutoChoices { get; } = [new(0, "Jamais"), new(1, "Chaque jour"), new(7, "Chaque semaine"), new(30, "Chaque mois")];

    [ObservableProperty] private string _headline = "Prêt à nettoyer";
    [ObservableProperty] private string _subLine = "";
    [ObservableProperty] private bool _isBusy;

    public CleanerViewModel()
    {
        foreach (var c in App.Cleaner.Categories)
            Items.Add(new CleanItem { Category = c, IsSelected = S.SelectedCategories.Contains(c.Id) });
        UpdateSub();
    }

    public void UpdateSub()
    {
        var total = App.Stats.Get(StatKeys.CleanerBytes);
        SubLine = (S.LastClean is { } d ? $"Dernier nettoyage : {d:dd/MM/yyyy à HH:mm}. " : "Aucun nettoyage pour l'instant. ")
                  + (total > 0 ? $"Total libéré avec ToolHub : {Format.Bytes(total)}." : "");
    }
}

public partial class CleanerPage : UserControl
{
    private readonly CleanerViewModel _vm = new();

    public CleanerPage()
    {
        InitializeComponent();
        DataContext = _vm;
        App.Cleaner.Progress += name => Dispatcher.BeginInvoke(() => { if (name.Length > 0) _vm.Headline = "Nettoyage : " + name + "…"; });
        App.Cleaner.BusyChanged += (_, _) => Dispatcher.BeginInvoke(() => _vm.IsBusy = App.Cleaner.IsBusy);
    }

    private async void OnAnalyze(object sender, RoutedEventArgs e)
    {
        _vm.IsBusy = true;
        long total = 0;
        try
        {
            foreach (var item in _vm.Items) item.SizeText = "…";
            foreach (var item in _vm.Items)
            {
                _vm.Headline = "Analyse : " + item.Category.Name + "…";
                long size = await App.Cleaner.AnalyzeAsync(item.Category);
                item.SizeText = size < 0 ? "mesuré à la fin" : size == 0 ? "vide" : Format.Bytes(size);
                if (item.IsSelected && size > 0) total += size;
            }
            _vm.Headline = $"{Format.Bytes(total)} récupérables dans la sélection";
        }
        catch (Exception ex) { _vm.Headline = "Analyse interrompue : " + ex.Message; }
        finally { _vm.IsBusy = App.Cleaner.IsBusy; }
    }

    private async void OnClean(object sender, RoutedEventArgs e)
    {
        var selected = _vm.Items.Where(i => i.IsSelected).ToList();
        if (selected.Count == 0) { _vm.Headline = "Cochez au moins une catégorie."; return; }
        var warn = selected.Where(i => i.Category.Warning is not null).Select(i => "• " + i.Category.Name + " : " + i.Category.Warning).ToList();
        if (warn.Count > 0 && System.Windows.MessageBox.Show("Attention :\n\n" + string.Join("\n\n", warn) + "\n\nContinuer ?", "ToolHub",
                MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;

        foreach (var i in selected) i.SizeText = "…";
        var result = await App.Cleaner.CleanSelectedAsync(notify: false, includeLong: true, onCategory: (c, r) =>
            Dispatcher.BeginInvoke(() =>
            {
                var item = _vm.Items.First(i => i.Category == c);
                item.SizeText = r.Bytes > 0 ? "− " + Format.Bytes(r.Bytes) : "rien";
            }));
        if (result is null) return;
        _vm.Headline = result.Bytes > 0 ? $"{Format.Bytes(result.Bytes)} libérés" : "Rien à supprimer, tout est déjà propre";
        _vm.UpdateSub();
        _vm.SubLine = $"{Format.Number(result.Files)} fichiers supprimés" + (result.Failed > 0 ? $", {Format.Number(result.Failed)} ignorés (en cours d'utilisation)." : ".") + " " + _vm.SubLine;
    }
}
