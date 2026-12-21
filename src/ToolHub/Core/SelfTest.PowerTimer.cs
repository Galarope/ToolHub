using System.Text;
using System.Windows;
using ToolHub.Features.PowerTimer;

namespace ToolHub.Core;

/// <summary>Tests du minuteur d'arrêt. L'action réelle est remplacée : le PC n'est jamais éteint.</summary>
internal static partial class SelfTest
{
    private static async Task TestPowerTimer(string outDir, StringBuilder report)
    {
        var pt = App.PowerTimer;
        var done = new List<(PowerAction action, bool force)>();
        pt.Simulate = (a, f) => done.Add((a, f));
        try
        {
            var bad = new List<string>();

            // Lecture de l'heure tapée.
            var now = new DateTime(2026, 12, 21, 22, 10, 0);
            void Expect(string text, DateTime? want)
            {
                var got = PowerTimerService.NextOccurrence(text, now);
                if (got != want) bad.Add($"heure « {text} » → {got?.ToString("dd/MM HH:mm") ?? "null"} au lieu de {want?.ToString("dd/MM HH:mm") ?? "null"}");
            }
            Expect("23:30", now.Date.AddHours(23.5));
            Expect("23h30", now.Date.AddHours(23.5));
            Expect("23 h", now.Date.AddHours(23));
            Expect("7h05", now.Date.AddDays(1).AddHours(7).AddMinutes(5));
            Expect("0705", now.Date.AddDays(1).AddHours(7).AddMinutes(5));
            Expect("22:10", now.Date.AddDays(1).AddHours(22).AddMinutes(10));
            Expect("25:00", null);
            Expect("12:75", null);
            Expect("bientôt", null);

            // Programmer, repousser : état, info-bulle, page.
            pt.ScheduleIn(PowerAction.Arreter, TimeSpan.FromMinutes(42), force: false);
            await Settle();
            var target = pt.Target;
            if (!pt.IsActive || target is null || Math.Abs((target.Value - DateTime.Now).TotalMinutes - 42) > 0.2) bad.Add("programmation à 42 min");
            if (App.Settings.PowerTimer.ScheduledAt != target) bad.Add("programmation non enregistrée dans les réglages");
            if (pt.Summary?.StartsWith("arrêt du PC") != true) bad.Add($"résumé « {pt.Summary} »");
            App.Shell.Navigate("powertimer");
            await Settle();
            Snap(App.Shell, Path.Combine(outDir, "powertimer-actif.png"));
            pt.Postpone(TimeSpan.FromMinutes(15));
            if (pt.Target is not { } t2 || Math.Abs((t2 - target!.Value).TotalMinutes - 15) > 0.01) bad.Add("« +15 min »");

            // Reprise après relance : conservée si à venir, abandonnée si dépassée.
            App.Settings.PowerTimer.ScheduledAt = DateTime.Now.AddMinutes(-30);
            pt.Restore();
            if (pt.IsActive) bad.Add("programmation dépassée reprise au démarrage");
            App.Settings.PowerTimer.ScheduledAt = DateTime.Now.AddMinutes(20);
            pt.Restore();
            if (!pt.IsActive) bad.Add("programmation à venir non reprise");
            pt.Cancel(notify: false);
            if (pt.IsActive || App.Settings.PowerTimer.ScheduledAt is not null) bad.Add("annulation");

            // Heure presque atteinte : l'avertissement donne quand même une minute, puis « Maintenant » exécute.
            pt.Schedule(PowerAction.Veille, DateTime.Now.AddSeconds(3), force: false);
            await Task.Delay(1500);
            await Settle();
            var warn = Application.Current.Windows.OfType<ShutdownWarningWindow>().FirstOrDefault();
            if (warn is null) bad.Add("fenêtre d'avertissement absente");
            else
            {
                Snap(warn, Path.Combine(outDir, "powertimer-avertissement.png"));
                if (pt.Remaining < TimeSpan.FromSeconds(50)) bad.Add($"avertissement de {pt.Remaining.TotalSeconds:0} s seulement");
            }
            if (done.Count > 0) bad.Add("exécuté avant la fin de l'avertissement");
            await pt.ExecuteNowAsync();
            await Settle();
            if (done.Count != 1 || done[0].action != PowerAction.Veille) bad.Add($"exécution : {done.Count} appel(s)");
            if (pt.IsActive || Application.Current.Windows.OfType<ShutdownWarningWindow>().Any()) bad.Add("toujours actif après exécution");

            // Fin du compte à rebours atteinte normalement.
            async Task<bool> WaitFor(Func<bool> condition, int ms = 5000)
            {
                for (int waited = 0; !condition() && waited < ms; waited += 100) await Task.Delay(100);
                return condition();
            }
            pt.Schedule(PowerAction.Redemarrer, DateTime.Now.AddSeconds(3), force: true);
            if (!await WaitFor(() => pt.IsWarningShown)) bad.Add("avertissement non affiché (2ᵉ fois)");
            App.Settings.PowerTimer.ScheduledAt = DateTime.Now.AddSeconds(1); // avertissement affiché : on raccourcit la minute
            if (!await WaitFor(() => done.Count == 2) || done[1] != (PowerAction.Redemarrer, true)) bad.Add("fin du compte à rebours sans exécution");

            // PC en veille à l'heure prévue : rien n'est fait au réveil.
            int before = done.Count;
            pt.Schedule(PowerAction.Arreter, DateTime.Now.AddMinutes(-10), force: false);
            await WaitFor(() => !pt.IsActive);
            if (pt.IsActive || done.Count != before) bad.Add("heure manquée (veille) : exécuté ou toujours programmé");

            report.AppendLine(bad.Count == 0
                ? "[MINUTEUR OK] lecture de l'heure, programmer/repousser/annuler, reprise, avertissement d'une minute, exécution simulée, heure manquée"
                : "[MINUTEUR KO] " + string.Join(" ; ", bad));
        }
        catch (Exception ex) { report.AppendLine($"[EXC] minuteur : {ex}"); }
        finally
        {
            pt.Cancel(notify: false);
            pt.Simulate = null;
        }
    }
}
