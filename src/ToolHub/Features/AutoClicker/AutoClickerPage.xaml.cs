using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using ToolHub.Core;
using Wpf.Ui.Controls;

namespace ToolHub.Features.AutoClicker;

public sealed partial class AutoClickerViewModel : ObservableObject
{
    public AutoClickerSettings S => App.Settings.AutoClicker;
    public GameGuardSettings G => App.Settings.GameGuard;

    [ObservableProperty] private string _statusText = "Arrêté";
    [ObservableProperty] private string _detailText = "";
    [ObservableProperty] private string? _blockText;
    [ObservableProperty] private string _buttonText = "Démarrer";
    [ObservableProperty] private IconElement _buttonIcon = new SymbolIcon(SymbolRegular.Play24);
    [ObservableProperty] private Brush _statusBrush = Brushes.Gray;
    [ObservableProperty] private string _rateText = "";

    public AutoClickerViewModel()
    {
        S.PropertyChanged += (_, _) => UpdateRate();
        UpdateRate();
    }

    public void Refresh()
    {
        var ac = App.AutoClicker;
        var hk = S.Hotkey.IsEmpty ? "" : $" ou {S.Hotkey}";
        if (ac.IsCountingDown)
        {
            StatusText = $"Démarrage dans {ac.CountdownSeconds} s…";
            DetailText = "Placez la souris là où cliquer.";
            StatusBrush = Brushes.Orange;
        }
        else if (ac.IsRunning)
        {
            StatusText = "En marche";
            DetailText = $"{Format.Number(ac.SessionClicks)} clics pendant cette session. Arrêt : bouton{hk}.";
            StatusBrush = new SolidColorBrush(Color.FromRgb(34, 197, 94));
        }
        else
        {
            StatusText = "Arrêté";
            DetailText = ac.SessionClicks > 0
                ? $"Dernière session : {Format.Number(ac.SessionClicks)} clics. Total : {Format.Number(App.Stats.Get(StatKeys.Clicks))}."
                : $"Démarrez avec le bouton (3 s pour placer la souris){hk}.";
            StatusBrush = Brushes.Gray;
        }
        BlockText = ac.LastBlockReason;
        bool on = ac.IsRunning;
        ButtonText = on ? "Arrêter" : "Démarrer";
        ButtonIcon = new SymbolIcon(on ? SymbolRegular.Stop24 : SymbolRegular.Play24);
    }

    private void UpdateRate()
    {
        double ms = S.TotalIntervalMs;
        double perSec = 1000.0 / ms * (S.ClickKind == ClickKind.Double ? 2 : 1);
        RateText = perSec >= 1
            ? $"Soit environ {perSec:0.#} clic(s) par seconde."
            : $"Soit un clic toutes les {Format.Duration(TimeSpan.FromMilliseconds(ms))}.";
    }
}

public partial class AutoClickerPage : UserControl, INavigationAware
{
    private readonly AutoClickerViewModel _vm = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(250) };

    public AutoClickerPage()
    {
        InitializeComponent();
        DataContext = _vm;
        App.AutoClicker.StateChanged += (_, _) => Dispatcher.BeginInvoke(_vm.Refresh);
        _timer.Tick += (_, _) => { if (App.AutoClicker.IsRunning) _vm.Refresh(); };
        Loaded += (_, _) => _timer.Start();
        Unloaded += (_, _) => _timer.Stop();
        LoadGames();
        _vm.Refresh();
    }

    public void OnNavigatedTo() => _vm.Refresh();

    private void OnToggle(object sender, RoutedEventArgs e) => App.AutoClicker.Toggle(fromUi: true);

    private void OnPickPosition(object sender, RoutedEventArgs e)
    {
        var win = Window.GetWindow(this);
        win?.Hide();
        try
        {
            var r = SelectionOverlay.Pick(PickMode.Point);
            if (r is not null)
            {
                _vm.S.FixedX = r.Point.X;
                _vm.S.FixedY = r.Point.Y;
            }
        }
        finally { App.Shell.ShowAndActivate(); }
    }

    private void LoadGames() => GamesBox.Text = string.Join(Environment.NewLine, App.Settings.GameGuard.Processes);

    private void OnGamesLostFocus(object sender, RoutedEventArgs e)
    {
        var list = GamesBox.Text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var procs = App.Settings.GameGuard.Processes;
        if (list.SequenceEqual(procs)) return;
        procs.Clear();
        foreach (var p in list) procs.Add(p);
    }

    private void OnResetGames(object sender, RoutedEventArgs e)
    {
        var procs = App.Settings.GameGuard.Processes;
        procs.Clear();
        foreach (var p in GameGuardSettings.DefaultProcesses) procs.Add(p);
        LoadGames();
    }

    private async void OnAddForeground(object sender, RoutedEventArgs e)
    {
        var btn = (Wpf.Ui.Controls.Button)sender;
        btn.IsEnabled = false;
        for (int i = 5; i > 0; i--) { btn.Content = $"Basculez sur le jeu… {i}"; await Task.Delay(1000); }
        var name = App.Guard.ForegroundProcessName();
        btn.Content = "Ajouter le jeu au premier plan dans 5 s";
        btn.IsEnabled = true;
        if (string.IsNullOrEmpty(name) || name.Equals("ToolHub", StringComparison.OrdinalIgnoreCase)) return;
        if (!App.Settings.GameGuard.Processes.Contains(name, StringComparer.OrdinalIgnoreCase))
            App.Settings.GameGuard.Processes.Add(name);
        LoadGames();
        App.Tray.Notify("Jeu protégé ajouté", name);
    }
}
