using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using ToolHub.Core;

namespace ToolHub.Features.PowerTimer;

public sealed record TimerPreset(string Label, int Minutes);

public sealed partial class PowerTimerViewModel : ObservableObject
{
    public PowerTimerSettings S => App.Settings.PowerTimer;

    public List<TimerPreset> Presets { get; } =
        [new("15 min", 15), new("30 min", 30), new("45 min", 45), new("1 h", 60), new("1 h 30", 90), new("2 h", 120), new("3 h", 180)];

    [ObservableProperty] private bool _isActive;
    [ObservableProperty] private string _statusText = "";
    [ObservableProperty] private string _detailText = "";
    [ObservableProperty] private Brush _statusBrush = Brushes.Gray;
    [ObservableProperty] private string _previewText = "";
    [ObservableProperty] private Brush _previewBrush = Brushes.Gray;
    [ObservableProperty] private bool _canSchedule;
    [ObservableProperty] private string _scheduleButtonText = "Programmer";

    public bool ShowForce => S.Action is PowerAction.Arreter or PowerAction.Redemarrer;

    public PowerTimerViewModel()
    {
        S.PropertyChanged += OnSettingChanged;
        Refresh();
    }

    private void OnSettingChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PowerTimerSettings.Action)) OnPropertyChanged(nameof(ShowForce));
        if (e.PropertyName is nameof(PowerTimerSettings.Action) or nameof(PowerTimerSettings.AtTime) or nameof(PowerTimerSettings.Minutes) or nameof(PowerTimerSettings.Time))
            Refresh();
    }

    /// <summary>Heure visée par les réglages actuels (null : heure illisible).</summary>
    public DateTime? ChosenTarget(DateTime now) => S.AtTime
        ? PowerTimerService.NextOccurrence(S.Time, now)
        : now.AddMinutes(Math.Clamp(S.Minutes, 1, 1440));

    public void Refresh()
    {
        var pt = App.PowerTimer;
        var now = DateTime.Now;
        IsActive = pt.IsActive;
        if (pt.Target is { } t)
        {
            StatusText = $"{PowerTimerService.Noun(pt.Action)} dans {PowerTimerService.FormatLeft(pt.Remaining)}";
            DetailText = $"Prévu {(t.Date == now.Date ? "à " : "")}{PowerTimerService.FormatAt(t, now)}."
                + (pt.IsWarningShown ? " La fenêtre d'avertissement est affichée." : " Une fenêtre vous préviendra une minute avant.");
            StatusBrush = Brushes.Orange;
        }
        else
        {
            StatusText = "Aucun arrêt programmé";
            DetailText = "Choisissez une action et un délai ci-dessous, puis « Programmer ».";
            StatusBrush = Brushes.Gray;
        }

        var target = ChosenTarget(now);
        CanSchedule = target is not null;
        ScheduleButtonText = pt.IsActive ? "Reprogrammer" : "Programmer";
        if (target is { } at)
        {
            string verb = S.Action switch
            {
                PowerAction.Redemarrer => "redémarrera",
                PowerAction.Veille => "se mettra en veille",
                PowerAction.VeilleProlongee => "passera en veille prolongée",
                _ => "s'éteindra",
            };
            PreviewText = $"Le PC {verb} {(at.Date == now.Date ? "à " : "")}{PowerTimerService.FormatAt(at, now)}, dans {PowerTimerService.FormatLeft(at - now)}."
                + (pt.IsActive ? " Remplace la programmation en cours." : "");
            PreviewBrush = (Brush)Application.Current.FindResource("TextFillColorSecondaryBrush");
        }
        else
        {
            PreviewText = "Heure illisible : tapez par exemple 23:30, 23h30 ou 7h.";
            PreviewBrush = (Brush)Application.Current.FindResource("SystemFillColorCriticalBrush");
        }
    }
}

public partial class PowerTimerPage : UserControl, INavigationAware
{
    private readonly PowerTimerViewModel _vm = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };

    public PowerTimerPage()
    {
        InitializeComponent();
        DataContext = _vm;
        App.PowerTimer.StateChanged += (_, _) => Dispatcher.BeginInvoke(_vm.Refresh);
        _timer.Tick += (_, _) => _vm.Refresh();
        Loaded += (_, _) => _timer.Start();
        Unloaded += (_, _) => _timer.Stop();
    }

    public void OnNavigatedTo() => _vm.Refresh();

    private void OnPreset(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: int min })
        {
            _vm.S.Minutes = min;
            _vm.S.AtTime = false;
        }
    }

    // Taper dans un champ choisit le mode correspondant.
    private void OnMinutesFocus(object sender, RoutedEventArgs e) => _vm.S.AtTime = false;
    private void OnTimeFocus(object sender, RoutedEventArgs e) => _vm.S.AtTime = true;

    private void OnSchedule(object sender, RoutedEventArgs e)
    {
        if (_vm.ChosenTarget(DateTime.Now) is not { } at) return;
        var s = _vm.S;
        App.PowerTimer.Schedule(s.Action, at, s.ForceClose && _vm.ShowForce);
    }

    private void OnPostpone(object sender, RoutedEventArgs e) => App.PowerTimer.Postpone(TimeSpan.FromMinutes(15));

    private void OnCancel(object sender, RoutedEventArgs e) => App.PowerTimer.Cancel(notify: false);
}
