using System.Diagnostics;
using ToolHub.Core;

namespace ToolHub.Features.AutoClicker;

/// <summary>
/// Auto-clicker en mode utilisateur : SendInput depuis un thread dédié, minuterie haute précision.
/// Aucun pilote, aucune injection, et il s'arrête dès qu'un jeu protégé passe au premier plan.
/// </summary>
public sealed class AutoClickerService(AutoClickerSettings settings, GameGuard guard)
{
    private CancellationTokenSource? _cts;
    private Thread? _thread;
    private long _sessionClicks;

    public bool IsRunning { get; private set; }
    public bool IsCountingDown { get; private set; }
    public int CountdownSeconds { get; private set; }
    public long SessionClicks => Interlocked.Read(ref _sessionClicks);
    public string? LastBlockReason { get; private set; }

    /// <summary>Changement d'état (démarrage, arrêt, compte à rebours).</summary>
    public event EventHandler? StateChanged;

    public void OnHotkey()
    {
        if (settings.TriggerMode == TriggerMode.Maintenir)
        {
            if (!IsRunning) Start(0, settings.Hotkey);
        }
        else Toggle(fromUi: false);
    }

    /// <summary>Depuis l'interface, on laisse 3 s pour placer la souris (sinon on cliquerait sur le bouton).</summary>
    public void Toggle(bool fromUi)
    {
        if (IsRunning) Stop();
        else Start(fromUi ? 3 : 0, null);
    }

    public void Start(int countdownSeconds, Hotkey? holdKey)
    {
        if (IsRunning) return;
        var game = guard.BlockingGame();
        if (game is not null) { Blocked(game); return; }

        LastBlockReason = null;
        _cts = new CancellationTokenSource();
        Interlocked.Exchange(ref _sessionClicks, 0);
        IsRunning = true;
        var ct = _cts.Token;
        _thread = new Thread(() => Run(countdownSeconds, holdKey, ct)) { IsBackground = true, Name = "AutoClicker", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
        Raise();
    }

    public void Stop()
    {
        _cts?.Cancel();
    }

    private void Run(int countdown, Hotkey? holdKey, CancellationToken ct)
    {
        Native.timeBeginPeriod(1);
        var rnd = new Random();
        long clicks = 0;
        try
        {
            for (int i = countdown; i > 0; i--)
            {
                IsCountingDown = true; CountdownSeconds = i; Raise();
                if (ct.WaitHandle.WaitOne(1000)) return;
            }
            IsCountingDown = false; Raise();

            var sw = Stopwatch.StartNew();
            var limit = TimeSpan.FromSeconds(settings.DurationSeconds);
            double next = 0;

            while (!ct.IsCancellationRequested)
            {
                if (holdKey is not null && !InputSimulator.IsKeyDown(holdKey)) break;

                var game = guard.BlockingGame();
                if (game is not null) { Blocked(game); break; }

                if (settings.PositionMode == PositionMode.Fixe) InputSimulator.MoveTo(settings.FixedX, settings.FixedY);
                InputSimulator.Click(settings.Button);
                if (settings.ClickKind == ClickKind.Double) InputSimulator.Click(settings.Button);
                clicks++;
                Interlocked.Exchange(ref _sessionClicks, clicks);

                if (settings.RepeatMode == RepeatMode.NombreDeClics && clicks >= settings.RepeatCount) break;
                if (settings.RepeatMode == RepeatMode.Duree && sw.Elapsed >= limit) break;

                // Cadence calée sur l'horloge : pas de dérive quand l'intervalle est court.
                double interval = settings.TotalIntervalMs;
                if (settings.RandomMs > 0) interval += rnd.Next(-settings.RandomMs, settings.RandomMs + 1);
                next += Math.Max(1, interval);
                double wait = next - sw.Elapsed.TotalMilliseconds;
                if (wait < -500) next = sw.Elapsed.TotalMilliseconds; // on ne rattrape pas un gros retard
                else PreciseDelay.Wait(wait, ct);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Log.Error("Auto-clicker", ex); }
        finally
        {
            Native.timeEndPeriod(1);
            IsRunning = false;
            IsCountingDown = false;
            if (clicks > 0)
            {
                App.Stats.Add(StatKeys.Clicks, clicks);
                App.Stats.Add(StatKeys.AutoClickerRuns);
            }
            Raise();
        }
    }

    private void Blocked(string game)
    {
        LastBlockReason = $"Bloqué : {game} est un jeu protégé par un anti-cheat.";
        Raise();
        System.Windows.Application.Current.Dispatcher.BeginInvoke(() =>
            App.Tray.Notify("Auto-clicker bloqué", $"{game} est au premier plan. Ce jeu est dans la liste des jeux protégés.", warning: true));
    }

    private void Raise() => StateChanged?.Invoke(this, EventArgs.Empty);
}
