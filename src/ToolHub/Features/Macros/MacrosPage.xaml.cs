using System.Collections.Specialized;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using ToolHub.Core;

namespace ToolHub.Features.Macros;

public sealed partial class MacrosViewModel : ObservableObject
{
    public System.Collections.ObjectModel.ObservableCollection<Macro> Macros => App.Macros.Macros;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedHotkeyId), nameof(RunText))]
    private Macro? _selected;

    [ObservableProperty] private MacroStep? _selectedStep;

    /// <summary>Secondes restantes avant le démarrage lancé depuis « Tester » (0 = pas de décompte).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RunText))]
    private int _countdown;

    public string? SelectedHotkeyId => Selected is null ? null : "macro:" + Selected.Id;

    public string RunText => Selected is not null && App.Macros.IsRunning(Selected)
        ? (Countdown > 0 ? $"Démarre dans {Countdown}…" : "Arrêter")
        : "Tester";

    public void RefreshRun() => OnPropertyChanged(nameof(RunText));

    partial void OnSelectedChanged(Macro? oldValue, Macro? newValue)
    {
        if (oldValue is not null) oldValue.Steps.CollectionChanged -= OnStepsChanged;
        if (newValue is not null) newValue.Steps.CollectionChanged += OnStepsChanged;
        SelectedStep = null;
        Countdown = 0;
        Renumber();
    }

    private void OnStepsChanged(object? sender, NotifyCollectionChangedEventArgs e) => Renumber();

    private void Renumber()
    {
        if (Selected is null) return;
        for (int i = 0; i < Selected.Steps.Count; i++) Selected.Steps[i].Number = i + 1;
    }
}

/// <summary>Choisit l'éditeur en ligne selon la famille de l'étape.</summary>
public sealed class StepTemplateSelector : DataTemplateSelector
{
    public DataTemplate? Clavier { get; set; }
    public DataTemplate? Souris { get; set; }
    public DataTemplate? Deplacement { get; set; }
    public DataTemplate? Pause { get; set; }
    public DataTemplate? Texte { get; set; }
    public DataTemplate? Molette { get; set; }

    public override DataTemplate? SelectTemplate(object item, DependencyObject container) => (item as MacroStep)?.Category switch
    {
        StepCategory.Clavier => Clavier,
        StepCategory.Souris => Souris,
        StepCategory.Deplacement => Deplacement,
        StepCategory.Pause => Pause,
        StepCategory.Texte => Texte,
        StepCategory.Molette => Molette,
        _ => null,
    };
}

public partial class MacrosPage : UserControl
{
    public static readonly IValueConverter StepShortLabel = new StepShortLabelConverter();
    public static readonly IValueConverter BoolIndex = new BoolIndexConverter();
    public static readonly MacroStepType[] KeyTypes = [MacroStepType.Touche, MacroStepType.ToucheEnfoncee, MacroStepType.ToucheRelachee];
    public static readonly MacroStepType[] MouseTypes = [MacroStepType.Clic, MacroStepType.BoutonEnfonce, MacroStepType.BoutonRelache];

    private readonly MacrosViewModel _vm = new();
    private readonly DispatcherTimer _countdownTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private Point _dragStart;
    private MacroStep? _dragStep;

    public MacrosPage()
    {
        InitializeComponent();
        DataContext = _vm;
        _vm.Selected = _vm.Macros.FirstOrDefault();
        App.Macros.RunningChanged += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            if (_vm.Selected is null || !App.Macros.IsRunning(_vm.Selected)) { _countdownTimer.Stop(); _vm.Countdown = 0; }
            _vm.RefreshRun();
        });
        _countdownTimer.Tick += (_, _) =>
        {
            if (--_vm.Countdown <= 0) { _countdownTimer.Stop(); _vm.Countdown = 0; }
        };
        StepList.PreviewKeyDown += OnStepListKey;
    }

    // ---------- Macros ----------
    private void OnNew(object sender, RoutedEventArgs e)
    {
        var m = new Macro { Name = $"Macro {_vm.Macros.Count + 1}", StepDelayMs = 50 };
        _vm.Macros.Add(m);
        _vm.Selected = m;
    }

    private void OnDuplicate(object sender, RoutedEventArgs e)
    {
        if (_vm.Selected is not { } src) return;
        var m = new Macro { Name = src.Name + " (copie)", RepeatCount = src.RepeatCount, SpeedPercent = src.SpeedPercent, StepDelayMs = src.StepDelayMs };
        foreach (var s in src.Steps) m.Steps.Add(s.Clone());
        _vm.Macros.Add(m);
        _vm.Selected = m;
    }

    private void OnDelete(object sender, RoutedEventArgs e)
    {
        if (_vm.Selected is not { } m) return;
        var r = System.Windows.MessageBox.Show($"Supprimer la macro « {m.Name} » ?", "ToolHub", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (r != MessageBoxResult.Yes) return;
        int i = _vm.Macros.IndexOf(m);
        _vm.Macros.Remove(m);
        App.Macros.RegisterHotkeys();
        _vm.Selected = _vm.Macros.Count > 0 ? _vm.Macros[Math.Min(i, _vm.Macros.Count - 1)] : null;
    }

    private void OnRun(object sender, RoutedEventArgs e)
    {
        if (_vm.Selected is not { } m) return;
        if (App.Macros.IsRunning(m)) { App.Macros.Toggle(m); return; }
        if (m.Steps.Count == 0) return;
        App.Macros.Toggle(m, countdownSeconds: 3);
        if (!App.Macros.IsRunning(m)) return;   // bloquée (jeu protégé)
        _vm.Countdown = 3;
        _countdownTimer.Start();
    }

    // ---------- Étapes ----------
    private void OnAddStep(object sender, RoutedEventArgs e)
    {
        var type = Enum.Parse<MacroStepType>((string)((FrameworkElement)sender).Tag);
        AddStep(type);
    }

    private async void AddStep(MacroStepType type)
    {
        if (_vm.Selected is not { } m) return;
        var step = new MacroStep { Type = type };
        if (type == MacroStepType.Attendre) step.DelayMs = 500;
        if (type == MacroStepType.Deplacer && !PickPoint(step)) return;   // un déplacement sans point n'a pas de sens

        int idx = _vm.SelectedStep is { } cur ? m.Steps.IndexOf(cur) + 1 : m.Steps.Count;
        m.Steps.Insert(idx, step);
        _vm.SelectedStep = step;
        StepList.ScrollIntoView(step);

        // On place directement le curseur dans le champ à remplir.
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Loaded);
        if (StepList.ItemContainerGenerator.ContainerFromItem(step) is not ListBoxItem row) return;
        Control? target = type switch
        {
            MacroStepType.Touche => FindDescendant<Controls.HotkeyBox>(row),
            MacroStepType.Texte => FindDescendant<TextBox>(row),
            MacroStepType.Attendre => FindDescendant<Wpf.Ui.Controls.NumberBox>(row),
            _ => null,
        };
        if (target is null) return;
        target.Focus();
        Keyboard.Focus(target);
        if (target is TextBox tb and not Controls.HotkeyBox) tb.SelectAll();
    }

    private static MacroStep? StepOf(object sender) => (sender as FrameworkElement)?.DataContext as MacroStep;

    private void OnRowMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (StepOf(sender) is { } s) _vm.SelectedStep = s;
    }

    private void OnStepUp(object sender, RoutedEventArgs e) => MoveStep(StepOf(sender), -1);
    private void OnStepDown(object sender, RoutedEventArgs e) => MoveStep(StepOf(sender), 1);

    private void MoveStep(MacroStep? s, int delta)
    {
        if (s is null || _vm.Selected is not { } m) return;
        int i = m.Steps.IndexOf(s), j = i + delta;
        if (i < 0 || j < 0 || j >= m.Steps.Count) return;
        m.Steps.Move(i, j);
        _vm.SelectedStep = s;
    }

    private void OnStepDuplicate(object sender, RoutedEventArgs e)
    {
        if (StepOf(sender) is not { } s || _vm.Selected is not { } m) return;
        var copy = s.Clone();
        m.Steps.Insert(m.Steps.IndexOf(s) + 1, copy);
        _vm.SelectedStep = copy;
    }

    private void OnStepDelete(object sender, RoutedEventArgs e)
    {
        if (StepOf(sender) is { } s) DeleteStep(s);
    }

    private void DeleteStep(MacroStep s)
    {
        if (_vm.Selected is not { } m) return;
        int i = m.Steps.IndexOf(s);
        m.Steps.Remove(s);
        _vm.SelectedStep = m.Steps.Count > 0 ? m.Steps[Math.Clamp(i - 1, 0, m.Steps.Count - 1)] : null;
    }

    private void OnStepListKey(object sender, KeyEventArgs e)
    {
        // Suppr efface l'étape sélectionnée, sauf si on est en train de saisir dans un champ.
        if (e.Key != Key.Delete || Keyboard.FocusedElement is TextBox || _vm.SelectedStep is not { } s) return;
        DeleteStep(s);
        e.Handled = true;
    }

    private void OnPickStepPosition(object sender, RoutedEventArgs e)
    {
        if (StepOf(sender) is { } s) PickPoint(s);
    }

    private void OnResetPosition(object sender, RoutedEventArgs e)
    {
        if (StepOf(sender) is { } s) s.UseCurrentPosition = true;
    }

    private static bool PickPoint(MacroStep s)
    {
        App.Shell.Hide();
        try
        {
            var r = SelectionOverlay.Pick(PickMode.Point);
            if (r is null) return false;
            s.X = r.Point.X; s.Y = r.Point.Y; s.UseCurrentPosition = false;
            return true;
        }
        finally { App.Shell.ShowAndActivate(); }
    }

    // ---------- Glisser-déposer pour réordonner ----------
    private void OnGripDown(object sender, MouseButtonEventArgs e)
    {
        _dragStart = e.GetPosition(this);
        _dragStep = StepOf(sender);
    }

    private void OnGripMove(object sender, MouseEventArgs e)
    {
        if (_dragStep is null || e.LeftButton != MouseButtonState.Pressed) { _dragStep = null; return; }
        var d = e.GetPosition(this) - _dragStart;
        if (Math.Abs(d.Y) < SystemParameters.MinimumVerticalDragDistance && Math.Abs(d.X) < SystemParameters.MinimumHorizontalDragDistance) return;
        var s = _dragStep;
        _dragStep = null;
        DragDrop.DoDragDrop((DependencyObject)sender, new DataObject(typeof(MacroStep), s), DragDropEffects.Move);
    }

    private void OnStepDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(typeof(MacroStep)) ? DragDropEffects.Move : DragDropEffects.None;
        if (StepUnder(e) is { } target) _vm.SelectedStep = target;   // repère visuel de la destination
        e.Handled = true;
    }

    private void OnStepDrop(object sender, DragEventArgs e)
    {
        if (_vm.Selected is not { } m || e.Data.GetData(typeof(MacroStep)) is not MacroStep s) return;
        int from = m.Steps.IndexOf(s);
        int to = StepUnder(e) is { } target ? m.Steps.IndexOf(target) : m.Steps.Count - 1;
        if (from >= 0 && to >= 0 && from != to) m.Steps.Move(from, to);
        _vm.SelectedStep = s;
    }

    private static MacroStep? StepUnder(DragEventArgs e)
    {
        var d = e.OriginalSource as DependencyObject;
        while (d is not null and not ListBoxItem)
            d = d is Visual or Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        return (d as ListBoxItem)?.DataContext as MacroStep;
    }

    private static T? FindDescendant<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T t) return t;
            if (FindDescendant<T>(child) is { } found) return found;
        }
        return null;
    }

    // ---------- Enregistrement ----------
    private async void OnRecord(object sender, RoutedEventArgs e)
    {
        if (_vm.Selected is not { } m) return;
        App.Shell.WindowState = WindowState.Minimized;
        await Task.Delay(300);

        using var recorder = new MacroRecorder();
        var panel = new RecordingPanel("Enregistrement de vos actions…");
        panel.Show();
        recorder.IgnoreArea = () => panel.PhysicalBounds;
        App.Hotkeys.Suspend();
        recorder.Start();
        var tcs = new TaskCompletionSource();
        panel.StopRequested += (_, _) => tcs.TrySetResult();
        await tcs.Task;
        var steps = recorder.Stop();
        App.Hotkeys.Resume();
        panel.Close();

        foreach (var s in steps) m.Steps.Add(s);
        App.Shell.ShowAndActivate();
        if (steps.Count > 0)
        {
            StepList.ScrollIntoView(steps[^1]);
            App.Tray.Notify("Macro enregistrée", $"{steps.Count} étape(s) ajoutée(s) à « {m.Name} ». Vérifiez-les puis cliquez sur « Tester ».");
        }
    }

    private sealed class StepShortLabelConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value switch
        {
            MacroStepType.Touche => "Appuyer sur",
            MacroStepType.ToucheEnfoncee => "Maintenir",
            MacroStepType.ToucheRelachee => "Relâcher",
            MacroStepType.Clic => "Clic",
            MacroStepType.BoutonEnfonce => "Enfoncer",
            MacroStepType.BoutonRelache => "Relâcher",
            _ => value?.ToString() ?? "",
        };
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
    }

    private sealed class BoolIndexConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value is true ? 1 : 0;
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => value is int i && i == 1;
    }
}

/// <summary>Petit panneau flottant « Enregistrement en cours » avec chronomètre et bouton Arrêter.</summary>
public sealed class RecordingPanel : Window
{
    private readonly TextBlock _time = new() { Foreground = Brushes.White, FontSize = 13, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 12, 0), FontFamily = new FontFamily("Consolas") };
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly DateTime _start = DateTime.Now;
    public event EventHandler? StopRequested;

    public RecordingPanel(string title, bool excludeFromCapture = false)
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        ShowActivated = false;

        var stop = new Button { Content = "Arrêter", Padding = new Thickness(12, 4, 12, 4), Cursor = System.Windows.Input.Cursors.Hand };
        stop.Click += (_, _) => StopRequested?.Invoke(this, EventArgs.Empty);
        var dot = new System.Windows.Shapes.Ellipse { Width = 10, Height = 10, Fill = Brushes.Red, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 8, 0) };
        var label = new TextBlock { Text = title, Foreground = Brushes.White, FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        sp.Children.Add(dot); sp.Children.Add(label); sp.Children.Add(_time); sp.Children.Add(stop);
        var border = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(235, 28, 28, 32)), CornerRadius = new CornerRadius(10),
            BorderBrush = new SolidColorBrush(Color.FromArgb(80, 255, 255, 255)), BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 8, 8, 8), Child = sp,
        };
        border.MouseLeftButtonDown += (_, e) => { if (e.OriginalSource is not Button) DragMove(); };
        Content = border;

        _timer.Tick += (_, _) => _time.Text = (DateTime.Now - _start).ToString(@"mm\:ss");
        _timer.Start();
        _time.Text = "00:00";

        Loaded += (_, _) =>
        {
            var wa = SystemParameters.WorkArea;
            Left = wa.Left + (wa.Width - ActualWidth) / 2;
            Top = wa.Top + 16;
            if (excludeFromCapture) Native.SetWindowDisplayAffinity(new WindowInteropHelper(this).Handle, Native.WDA_EXCLUDEFROMCAPTURE);
        };
        Closed += (_, _) => _timer.Stop();
    }

    /// <summary>Position du panneau en pixels physiques.</summary>
    public System.Drawing.Rectangle PhysicalBounds
    {
        get
        {
            var h = new WindowInteropHelper(this).Handle;
            if (h == IntPtr.Zero) return System.Drawing.Rectangle.Empty;
            Native.GetWindowRect(h, out var r);
            return new System.Drawing.Rectangle(r.Left, r.Top, r.Width, r.Height);
        }
    }
}
