using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using ToolHub.Core;

namespace ToolHub.Features.PowerTimer;

/// <summary>
/// Minuteur d'arrêt : éteint, redémarre ou met le PC en veille à l'heure prévue.
/// L'heure cible est une heure réelle (pas un compte à rebours) : elle survit à une relance de ToolHub.
/// Une fenêtre prévient toujours une minute avant, pour annuler ou repousser.
/// </summary>
public sealed partial class PowerTimerService
{
    /// <summary>Durée de la fenêtre d'avertissement finale.</summary>
    public static readonly TimeSpan WarningTime = TimeSpan.FromSeconds(60);
    /// <summary>Notification quelques minutes avant.</summary>
    private static readonly TimeSpan NoticeTime = TimeSpan.FromMinutes(5);
    /// <summary>Au-delà de ce retard (PC en veille à l'heure prévue), on n'agit pas au réveil.</summary>
    private static readonly TimeSpan MissedTolerance = TimeSpan.FromMinutes(2);

    private readonly PowerTimerSettings _s;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private ShutdownWarningWindow? _warning;
    private bool _warned, _noticeShown, _executing;

    /// <summary>Programmation, annulation ou exécution (pas à chaque seconde).</summary>
    public event EventHandler? StateChanged;

    /// <summary>Remplace l'action réelle (test) : rien n'est éteint.</summary>
    internal Action<PowerAction, bool>? Simulate { get; set; }

    public PowerTimerService(PowerTimerSettings settings)
    {
        _s = settings;
        _timer.Tick += (_, _) => Tick();
    }

    public bool IsActive => _s.ScheduledAt is not null;
    public DateTime? Target => _s.ScheduledAt;
    public PowerAction Action => _s.ScheduledAction;
    public TimeSpan Remaining => _s.ScheduledAt is { } t && t > DateTime.Now ? t - DateTime.Now : TimeSpan.Zero;
    public bool IsWarningShown => _warning is not null;

    /// <summary>« arrêt du PC à 23:45 » (info-bulle, menus), ou null si rien n'est programmé.</summary>
    public string? Summary
    {
        get
        {
            if (_s.ScheduledAt is not { } t) return null;
            var noun = Noun(_s.ScheduledAction);
            return char.ToLower(noun[0]) + noun[1..] + (t.Date == DateTime.Today ? " à " : " ") + FormatAt(t, DateTime.Now);
        }
    }

    /// <summary>« Arrêt du PC », « Redémarrage »… pour les messages.</summary>
    public static string Noun(PowerAction a) => a switch
    {
        PowerAction.Redemarrer => "Redémarrage du PC",
        PowerAction.Veille => "Mise en veille",
        PowerAction.VeilleProlongee => "Veille prolongée",
        _ => "Arrêt du PC",
    };

    /// <summary>« 42 min 10 s », « 1 h 05 min ».</summary>
    public static string FormatLeft(TimeSpan t)
    {
        if (t < TimeSpan.Zero) t = TimeSpan.Zero;
        if (t.TotalHours >= 1) return $"{(int)t.TotalHours} h {t.Minutes:00} min";
        if (t.TotalMinutes >= 1) return $"{t.Minutes} min {t.Seconds:00} s";
        return $"{(int)Math.Ceiling(t.TotalSeconds)} s";
    }

    /// <summary>« 23:45 », ou « demain à 07:00 ».</summary>
    public static string FormatAt(DateTime at, DateTime now)
        => at.Date == now.Date ? at.ToString("HH:mm") : at.Date == now.Date.AddDays(1) ? "demain à " + at.ToString("HH:mm") : at.ToString("dddd d MMMM 'à' HH:mm", CultureInfo.GetCultureInfo("fr-FR"));

    /// <summary>Prochaine occurrence d'une heure tapée (« 23:30 », « 23h30 », « 7h », « 0705 ») ; null si illisible.</summary>
    public static DateTime? NextOccurrence(string? text, DateTime now)
    {
        var m = TimeRegex().Match(text?.Trim() ?? "");
        if (!m.Success) return null;
        int h = int.Parse(m.Groups["h"].Value), min = m.Groups["m"].Success ? int.Parse(m.Groups["m"].Value) : 0;
        if (h > 23 || min > 59) return null;
        var at = now.Date.AddHours(h).AddMinutes(min);
        return at <= now ? at.AddDays(1) : at;
    }

    [GeneratedRegex(@"^(?<h>\d{1,2})\s*(?:[:hH.]\s*(?<m>\d{2})?)?$|^(?<h>\d{2})(?<m>\d{2})$")]
    private static partial Regex TimeRegex();

    // ---------- Programmation ----------
    public void ScheduleIn(PowerAction action, TimeSpan delay, bool force, bool notify = false) => Schedule(action, DateTime.Now + delay, force, notify);

    /// <summary>Remplace toute programmation en cours.</summary>
    public void Schedule(PowerAction action, DateTime at, bool force, bool notify = false)
    {
        CloseWarning();
        _s.ScheduledAction = action;
        _s.ScheduledForce = force;
        _s.ScheduledAt = at;
        ResetWarnings();
        _timer.Start();
        Log.Info($"Minuteur d'arrêt : {action} prévu le {at:dd/MM HH:mm:ss}" + (force ? " (fermeture forcée)" : ""));
        if (notify)
            App.Tray.Notify($"{Noun(action)} programmé", $"Prévu {(at.Date == DateTime.Today ? "à " : "")}{FormatAt(at, DateTime.Now)}. Cliquez pour annuler ou modifier.", OpenPage, force: true);
        Changed();
    }

    /// <summary>Reprend la programmation enregistrée (ToolHub relancé, par exemple après une mise à jour).</summary>
    public void Restore()
    {
        if (_s.ScheduledAt is not { } t) return;
        if (DateTime.Now - t > MissedTolerance)
        {
            Log.Info($"Minuteur d'arrêt : programmation du {t:dd/MM HH:mm} dépassée, abandonnée");
            _s.ScheduledAt = null;
            return;
        }
        ResetWarnings();
        _timer.Start();
        Log.Info($"Minuteur d'arrêt : reprise ({_s.ScheduledAction} le {t:dd/MM HH:mm})");
        Changed();
    }

    /// <summary>Repousse l'heure prévue (bouton « +10 min » de l'avertissement, « +15 min » de la page).</summary>
    public void Postpone(TimeSpan by)
    {
        if (_s.ScheduledAt is not { } t) return;
        var at = (t > DateTime.Now ? t : DateTime.Now) + by;
        _s.ScheduledAt = at;
        if (at - DateTime.Now > WarningTime) CloseWarning();
        ResetWarnings();
        Log.Info($"Minuteur d'arrêt : repoussé à {at:HH:mm:ss}");
        Changed();
    }

    public void Cancel(bool notify = true)
    {
        if (_s.ScheduledAt is null) return;
        var action = _s.ScheduledAction;
        _s.ScheduledAt = null;
        _timer.Stop();
        CloseWarning();
        Log.Info("Minuteur d'arrêt : annulé");
        if (notify) App.Tray.Notify($"{Noun(action)} annulé", "Plus rien n'est programmé.");
        Changed();
    }

    private void ResetWarnings()
    {
        var left = Remaining;
        _warned = _warning is not null;
        // Pas de notification « dans 5 minutes » juste après avoir programmé 3 minutes.
        _noticeShown = left <= NoticeTime;
    }

    private void Tick()
    {
        if (_s.ScheduledAt is not { } t || _executing) { _timer.Stop(); return; }
        var left = t - DateTime.Now;

        if (-left > MissedTolerance)
        {
            // Le PC dormait à l'heure prévue : ne pas l'éteindre d'un coup au réveil.
            var action = _s.ScheduledAction;
            Cancel(notify: false);
            App.Tray.Notify($"{Noun(action)} annulé", $"Le PC était en veille à {t:HH:mm} : ToolHub ne l'a pas fait au réveil.", warning: true);
            return;
        }

        if (left <= WarningTime && !_warned)
        {
            // Toujours une vraie minute pour réagir (heure atteinte pendant une veille courte, reprise tardive…).
            if (left < WarningTime - TimeSpan.FromSeconds(5))
            {
                t = DateTime.Now + WarningTime;
                _s.ScheduledAt = t;
                left = WarningTime;
            }
            _warned = true;
            ShowWarning();
        }
        else if (left <= NoticeTime && !_noticeShown)
        {
            _noticeShown = true;
            int min = (int)Math.Ceiling(left.TotalMinutes);
            App.Tray.Notify($"{Noun(_s.ScheduledAction)} dans {min} minute{(min > 1 ? "s" : "")}", "Enregistrez votre travail. Cliquez pour annuler ou repousser.", OpenPage, force: true);
        }

        _warning?.Update(left);
        if (left <= TimeSpan.Zero && _warned) _ = ExecuteNowAsync();
    }

    // ---------- Exécution ----------
    /// <summary>Exécute tout de suite l'action programmée (fin du compte à rebours ou « Maintenant »).</summary>
    public async Task ExecuteNowAsync()
    {
        if (_executing || _s.ScheduledAt is null) return;
        _executing = true;
        var action = _s.ScheduledAction;
        bool force = _s.ScheduledForce;
        _s.ScheduledAt = null;
        _timer.Stop();
        CloseWarning();
        Changed();
        Log.Info($"Minuteur d'arrêt : exécution ({action})");
        try
        {
            if (Simulate is not null) { Simulate(action, force); return; }
            // Copie de test (TOOLHUB_DATA) : on n'éteint pas le PC.
            if (Environment.GetEnvironmentVariable("TOOLHUB_DATA") is { Length: > 0 })
            {
                App.Tray.Notify("Simulation (copie de test)", $"{Noun(action)} : rien n'a été fait.", force: true);
                return;
            }

            if (action is PowerAction.Arreter or PowerAction.Redemarrer)
            {
                // La vidéo en cours est finalisée et tout est enregistré avant que Windows ne ferme ToolHub.
                if (App.Recorder.IsRecording)
                    try { await App.Recorder.StopAsync(); } catch (Exception ex) { Log.Error("Arrêt de la vidéo avant l'arrêt du PC", ex); }
                App.Notes.SaveNow();
                App.Settings.Flush();
            }
            else App.Settings.Flush();

            var error = await Task.Run(() => Run(action, force));
            if (error is not null)
            {
                Log.Warn($"Minuteur d'arrêt : {error}");
                App.Tray.Notify($"{Noun(action)} impossible", error, warning: true);
            }
        }
        catch (Exception ex)
        {
            Log.Error("Minuteur d'arrêt", ex);
            App.Tray.Notify($"{Noun(action)} impossible", ex.Message, warning: true);
        }
        finally { _executing = false; }
    }

    /// <summary>Lance l'action ; renvoie un message d'erreur, ou null.</summary>
    private static string? Run(PowerAction action, bool force)
    {
        switch (action)
        {
            case PowerAction.Arreter:
            case PowerAction.Redemarrer:
            {
                // Sans /f, Windows laisse les applications proposer d'enregistrer (et peut attendre). Avec /t 0, /f n'est pas implicite.
                var args = (action == PowerAction.Arreter ? "/s" : "/r") + " /t 0" + (force ? " /f" : "");
                var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "shutdown.exe"), args) { UseShellExecute = false, CreateNoWindow = true };
                using var p = Process.Start(psi);
                if (p is null) return "shutdown.exe n'a pas pu être lancé.";
                if (!p.WaitForExit(15000)) return null; // Windows est déjà en train de fermer la session
                return p.ExitCode switch
                {
                    0 => null,
                    1190 => "Un arrêt est déjà prévu par Windows ou une autre application.",
                    _ => $"shutdown.exe a renvoyé le code {p.ExitCode}.",
                };
            }
            case PowerAction.Veille:
                return Native.SetSuspendState(false, false, false) ? null : "Windows a refusé la mise en veille.";
            case PowerAction.VeilleProlongee:
                return Native.SetSuspendState(true, false, false) ? null
                    : "Windows a refusé la veille prolongée : elle est peut-être désactivée (commande « powercfg /hibernate on » pour l'activer).";
        }
        return null;
    }

    // ---------- Avertissement ----------
    private void ShowWarning()
    {
        CloseWarning();
        _warning = new ShutdownWarningWindow(_s.ScheduledAction, _s.ScheduledForce);
        _warning.CancelRequested += (_, _) => Cancel();
        _warning.PostponeRequested += (_, _) => Postpone(TimeSpan.FromMinutes(10));
        _warning.NowRequested += (_, _) => _ = ExecuteNowAsync();
        _warning.Closed += (s, _) => { if (ReferenceEquals(s, _warning)) _warning = null; };
        _warning.Update(Remaining);
        _warning.Show();
        Changed();
    }

    private void CloseWarning()
    {
        var w = _warning;
        _warning = null;
        w?.Close();
    }

    private static void OpenPage()
    {
        App.Shell.ShowAndActivate();
        App.Shell.Navigate("powertimer");
    }

    private void Changed() => StateChanged?.Invoke(this, EventArgs.Empty);
}

/// <summary>Fenêtre d'avertissement en bas à droite, au premier plan sans voler le focus : compte à rebours, Annuler, +10 min, Maintenant.</summary>
public sealed class ShutdownWarningWindow : Window
{
    private readonly TextBlock _title = new() { Foreground = Brushes.White, FontSize = 16, FontWeight = FontWeights.SemiBold };
    private readonly PowerAction _action;

    public event EventHandler? CancelRequested, PostponeRequested, NowRequested;

    public ShutdownWarningWindow(PowerAction action, bool force)
    {
        _action = action;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        ShowActivated = false;
        Title = "ToolHub : " + PowerTimerService.Noun(action);

        bool closesApps = action is PowerAction.Arreter or PowerAction.Redemarrer;
        var hint = new TextBlock
        {
            Text = !closesApps ? "Cliquez sur Annuler pour garder le PC allumé."
                : force ? "Enregistrez votre travail : les applications seront fermées sans attendre."
                : "Enregistrez votre travail avant la fermeture des applications.",
            Foreground = new SolidColorBrush(Color.FromArgb(200, 255, 255, 255)), FontSize = 12, TextWrapping = TextWrapping.Wrap,
            MaxWidth = 330, Margin = new Thickness(0, 4, 0, 12),
        };

        Button Make(string text, bool primary, Action onClick)
        {
            var b = new Button
            {
                Content = text, Padding = new Thickness(14, 5, 14, 5), Margin = new Thickness(0, 0, 6, 0), Cursor = System.Windows.Input.Cursors.Hand,
                FontWeight = primary ? FontWeights.SemiBold : FontWeights.Normal,
            };
            b.Click += (_, _) => onClick();
            return b;
        }
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(Make("Annuler", true, () => CancelRequested?.Invoke(this, EventArgs.Empty)));
        buttons.Children.Add(Make("+10 min", false, () => PostponeRequested?.Invoke(this, EventArgs.Empty)));
        buttons.Children.Add(Make("Maintenant", false, () => NowRequested?.Invoke(this, EventArgs.Empty)));

        var icon = new Wpf.Ui.Controls.SymbolIcon(action is PowerAction.Veille or PowerAction.VeilleProlongee ? Wpf.Ui.Controls.SymbolRegular.WeatherMoon24 : Wpf.Ui.Controls.SymbolRegular.Power24)
        {
            FontSize = 26, Foreground = new SolidColorBrush(Color.FromRgb(0xF7, 0x8C, 0x0C)), Margin = new Thickness(0, 2, 14, 0), VerticalAlignment = VerticalAlignment.Top,
        };
        var text = new StackPanel();
        text.Children.Add(_title);
        text.Children.Add(hint);
        text.Children.Add(buttons);
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(icon);
        row.Children.Add(text);

        var border = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(240, 28, 28, 32)), CornerRadius = new CornerRadius(10),
            BorderBrush = new SolidColorBrush(Color.FromArgb(80, 255, 255, 255)), BorderThickness = new Thickness(1),
            Padding = new Thickness(18, 14, 14, 14), Child = row,
        };
        border.MouseLeftButtonDown += (_, e) => { if (e.OriginalSource is not Button) DragMove(); };
        Content = border;

        Loaded += (_, _) =>
        {
            var wa = SystemParameters.WorkArea;
            Left = wa.Right - ActualWidth - 16;
            Top = wa.Bottom - ActualHeight - 16;
        };
    }

    public void Update(TimeSpan left) => _title.Text = $"{PowerTimerService.Noun(_action)} dans {PowerTimerService.FormatLeft(left)}";
}
