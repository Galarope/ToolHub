using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Input;
using ToolHub.Core;

namespace ToolHub.Features.Macros;

/// <summary>Stockage, raccourcis et exécution des macros (SendInput, en mode utilisateur).</summary>
public sealed class MacroService
{
    private const string FileName = "macros.json";
    private readonly GameGuard _guard;
    private readonly Debouncer _saver;
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _running = new();
    private readonly HashSet<string> _registered = [];

    public ObservableCollection<Macro> Macros { get; }
    public event EventHandler? RunningChanged;

    public MacroService(GameGuard guard)
    {
        _guard = guard;
        var lib = JsonStore.Load<MacroLibrary>(FileName);
        if (lib.Macros.Count == 0) lib.Macros.Add(Example());
        Macros = new ObservableCollection<Macro>(lib.Macros);
        _saver = new Debouncer(TimeSpan.FromMilliseconds(800), () => JsonStore.Save(FileName, new MacroLibrary { Macros = Macros.ToList() }));
        Macros.CollectionChanged += (_, e) =>
        {
            if (e.NewItems != null) foreach (Macro m in e.NewItems) Watch(m);
            Changed();
        };
        foreach (var m in Macros) Watch(m);
    }

    private static Macro Example() => new()
    {
        Name = "Exemple : copier-coller dans un nouveau document",
        Steps =
        [
            new() { Type = MacroStepType.Touche, Combo = new Hotkey(ModifierKeys.Control, Key.C) },
            new() { Type = MacroStepType.Attendre, DelayMs = 150 },
            new() { Type = MacroStepType.Touche, Combo = new Hotkey(ModifierKeys.Control, Key.N) },
            new() { Type = MacroStepType.Attendre, DelayMs = 400 },
            new() { Type = MacroStepType.Touche, Combo = new Hotkey(ModifierKeys.Control, Key.V) },
        ],
    };

    private void Watch(Macro m)
    {
        m.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(Macro.Hotkey)) RegisterHotkeys();
            if (e.PropertyName != nameof(Macro.Summary)) m.NotifySummary();
            Changed();
        };
        m.Steps.CollectionChanged += (_, e) =>
        {
            if (e.NewItems != null) foreach (MacroStep s in e.NewItems) s.PropertyChanged += StepChanged;
            m.NotifySummary();
            Changed();
        };
        foreach (var s in m.Steps) s.PropertyChanged += StepChanged;
    }

    private void StepChanged(object? sender, PropertyChangedEventArgs e) => Changed();
    private void Changed() => _saver.Trigger();
    public void SaveNow() => _saver.Flush();

    public void RegisterHotkeys()
    {
        foreach (var id in _registered) App.Hotkeys.Remove(id);
        _registered.Clear();
        foreach (var m in Macros)
        {
            if (m.Hotkey.IsEmpty) continue;
            var macro = m;
            var id = "macro:" + m.Id;
            App.Hotkeys.Set(id, m.Hotkey, () => Toggle(macro));
            _registered.Add(id);
        }
    }

    public bool IsRunning(Macro m) => _running.ContainsKey(m.Id);

    public void Toggle(Macro m, int countdownSeconds = 0)
    {
        if (_running.TryRemove(m.Id, out var cts)) { cts.Cancel(); RunningChanged?.Invoke(this, EventArgs.Empty); return; }
        var game = _guard.BlockingGame();
        if (game is not null)
        {
            App.Tray.Notify("Macro bloquée", $"{game} est un jeu protégé par un anti-cheat.", warning: true);
            return;
        }
        var source = new CancellationTokenSource();
        _running[m.Id] = source;
        RunningChanged?.Invoke(this, EventArgs.Empty);
        var steps = m.Steps.Select(s => s.Clone()).ToList();
        int repeat = m.RepeatCount;
        double speed = Math.Clamp(m.SpeedPercent, 10, 1000) / 100.0;
        int stepDelay = Math.Max(0, m.StepDelayMs);
        var t = new Thread(() => Run(m, steps, repeat, speed, stepDelay, countdownSeconds, source.Token)) { IsBackground = true, Name = "Macro" };
        t.Start();
    }

    public void StopAll()
    {
        foreach (var kv in _running) kv.Value.Cancel();
        _running.Clear();
    }

    private void Run(Macro m, List<MacroStep> steps, int repeat, double speed, int stepDelay, int countdown, CancellationToken ct)
    {
        var heldKeys = new List<Hotkey>();
        var heldButtons = new List<MouseButtonKind>();
        Native.timeBeginPeriod(1);
        bool completed = false;
        try
        {
            for (int i = 0; i < countdown; i++) if (ct.WaitHandle.WaitOne(1000)) return;
            for (int n = 0; repeat == 0 || n < repeat; n++)
            {
                foreach (var s in steps)
                {
                    ct.ThrowIfCancellationRequested();
                    var game = _guard.BlockingGame();
                    if (game is not null)
                    {
                        System.Windows.Application.Current.Dispatcher.BeginInvoke(() =>
                            App.Tray.Notify("Macro arrêtée", $"{game} est un jeu protégé par un anti-cheat.", warning: true));
                        return;
                    }
                    Execute(s, speed, heldKeys, heldButtons, ct);
                    if (stepDelay > 0 && s.Type != MacroStepType.Attendre) PreciseDelay.Wait(stepDelay / speed, ct);
                }
                if (repeat == 0 && stepDelay == 0 && steps.All(s => s.Type != MacroStepType.Attendre)) PreciseDelay.Wait(10, ct); // garde-fou
            }
            completed = true;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Log.Error($"Macro {m.Name}", ex); }
        finally
        {
            // Ne jamais laisser une touche ou un bouton enfoncé.
            foreach (var k in heldKeys) InputSimulator.ComboUp(k);
            foreach (var b in heldButtons) InputSimulator.MouseUp(b);
            Native.timeEndPeriod(1);
            _running.TryRemove(m.Id, out _);
            App.Stats.Add(StatKeys.MacrosRun);
            RunningChanged?.Invoke(this, EventArgs.Empty);
            _ = completed;
        }
    }

    private static void Execute(MacroStep s, double speed, List<Hotkey> heldKeys, List<MouseButtonKind> heldButtons, CancellationToken ct)
    {
        switch (s.Type)
        {
            case MacroStepType.Touche: InputSimulator.Tap(s.Combo); break;
            case MacroStepType.ToucheEnfoncee: InputSimulator.ComboDown(s.Combo); heldKeys.Add(s.Combo); break;
            case MacroStepType.ToucheRelachee:
                InputSimulator.ComboUp(s.Combo);
                heldKeys.RemoveAll(k => k.Equals(s.Combo));
                break;
            case MacroStepType.Clic:
                if (!s.UseCurrentPosition) InputSimulator.MoveTo(s.X, s.Y);
                InputSimulator.Click(s.Button);
                break;
            case MacroStepType.BoutonEnfonce:
                if (!s.UseCurrentPosition) InputSimulator.MoveTo(s.X, s.Y);
                InputSimulator.MouseDown(s.Button); heldButtons.Add(s.Button);
                break;
            case MacroStepType.BoutonRelache:
                InputSimulator.MouseUp(s.Button); heldButtons.Remove(s.Button);
                break;
            case MacroStepType.Deplacer: InputSimulator.MoveTo(s.X, s.Y); break;
            case MacroStepType.Attendre: PreciseDelay.Wait(s.DelayMs / speed, ct); break;
            case MacroStepType.Texte: InputSimulator.TypeText(s.Text, (int)(8 / speed), ct); break;
            case MacroStepType.Molette: InputSimulator.Scroll(s.Amount); break;
        }
    }
}
