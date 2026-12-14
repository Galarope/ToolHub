using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ToolHub.Features.Capture;
using ToolHub.Features.Notes;

namespace ToolHub.Core;

/// <summary>Tests des captures épinglées et des rappels de notes.</summary>
internal static partial class SelfTest
{
    private static async Task TestPins(string outDir, StringBuilder report)
    {
        try
        {
            var img = new RenderTargetBitmap(300, 160, 96, 96, PixelFormats.Pbgra32);
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRectangle(new LinearGradientBrush(Colors.DarkOrange, Colors.Crimson, 0), null, new Rect(0, 0, 300, 160));
                dc.DrawText(new FormattedText("Épingle", System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                    new Typeface("Segoe UI"), 36, Brushes.White, 1.0), new Point(20, 50));
            }
            img.Render(dv);
            img.Freeze();

            var area = new System.Drawing.Rectangle(240, 220, 300, 160);
            var pin = PinWindow.Pin(img, area);
            await Settle();
            Snap(pin, Path.Combine(outDir, "pin.png"));

            // L'image doit recouvrir exactement la zone d'origine, en pixels physiques.
            var root = (FrameworkElement)pin.Content;
            var frame = (System.Windows.Controls.Border)root;
            var dpi = VisualTreeHelper.GetDpi(pin);
            Native.GetWindowRect(new WindowInteropHelper(pin).Handle, out var wr);
            int imgLeft = wr.Left + (int)Math.Round((frame.Margin.Left + 1) * dpi.DpiScaleX);
            int imgTop = wr.Top + (int)Math.Round((frame.Margin.Top + 1) * dpi.DpiScaleY);
            int imgW = (int)Math.Round((frame.ActualWidth - 2) * dpi.DpiScaleX);
            bool placed = Math.Abs(imgLeft - area.Left) <= 2 && Math.Abs(imgTop - area.Top) <= 2 && Math.Abs(imgW - area.Width) <= 2;
            report.AppendLine(placed ? "[EPINGLE OK] à la place et à la taille de la zone"
                : $"[EPINGLE KO] image en ({imgLeft}, {imgTop}) largeur {imgW}, attendu ({area.Left}, {area.Top}) largeur {area.Width}");

            // Zoom à la molette (simulé) puis fermeture de toutes les épingles.
            double before = frame.ActualWidth;
            const System.Reflection.BindingFlags priv = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
            typeof(PinWindow).GetMethod("SetZoom", priv)!.Invoke(pin, [2.0]);
            await Settle();
            bool zoomed = frame.ActualWidth > before * 1.8;
            var second = PinWindow.Pin(img);
            await Settle();
            int count = PinWindow.Count;
            PinWindow.CloseAll();
            await Settle();
            report.AppendLine(zoomed && count == 2 && PinWindow.Count == 0
                ? "[EPINGLE OK] zoom, plusieurs épingles, tout fermer"
                : $"[EPINGLE KO] zoom {before:0}→{frame.ActualWidth:0}, épingles ouvertes {count}, après fermeture {PinWindow.Count}");
        }
        catch (Exception ex) { report.AppendLine($"[EXC] épingles : {ex}"); }
    }

    private static async Task TestReminders(string outDir, StringBuilder report)
    {
        try
        {
            // Calcul des échéances (lundi 14/12/2026).
            var bad = new List<string>();
            void Check(string name, DateTime? got, DateTime? want) { if (got != want) bad.Add($"{name} : {got:dd/MM/yyyy HH:mm} au lieu de {want:dd/MM/yyyy HH:mm}"); }
            Check("chaque jour", Reminders.Next(new(2026, 12, 10, 9, 0, 0), ReminderRepeat.ChaqueJour, new(2026, 12, 14, 10, 0, 0)), new DateTime(2026, 12, 15, 9, 0, 0));
            Check("jours ouvrés", Reminders.Next(new(2026, 12, 11, 9, 0, 0), ReminderRepeat.JoursOuvres, new(2026, 12, 11, 9, 1, 0)), new DateTime(2026, 12, 14, 9, 0, 0));
            Check("chaque semaine", Reminders.Next(new(2026, 12, 1, 8, 30, 0), ReminderRepeat.ChaqueSemaine, new(2026, 12, 14, 12, 0, 0)), new DateTime(2026, 12, 15, 8, 30, 0));
            Check("chaque mois (31)", Reminders.Next(new(2026, 1, 31, 10, 0, 0), ReminderRepeat.ChaqueMois, new(2026, 2, 1, 0, 0, 0)), new DateTime(2026, 2, 28, 10, 0, 0));
            Check("une fois", Reminders.Next(new(2026, 12, 14, 9, 0, 0), ReminderRepeat.Jamais, new(2026, 12, 14, 10, 0, 0)), null);
            var now = new DateTime(2026, 12, 14, 15, 0, 0);
            var labels = new (DateTime when, ReminderRepeat r, string want)[]
            {
                (new(2026, 12, 14, 18, 0, 0), ReminderRepeat.Jamais, "Rappel aujourd'hui à 18:00"),
                (new(2026, 12, 15, 9, 0, 0), ReminderRepeat.ChaqueJour, "Rappel demain à 09:00 · chaque jour"),
                (new(2026, 12, 17, 9, 0, 0), ReminderRepeat.Jamais, "Rappel jeudi à 09:00"),
                (new(2027, 1, 4, 9, 0, 0), ReminderRepeat.Jamais, "Rappel le 04/01/2027 à 09:00"),
            };
            foreach (var (when, r, want) in labels)
                if (Reminders.Describe(when, r, now) is var got && got != want) bad.Add($"libellé « {got} » au lieu de « {want} »");
            report.AppendLine(bad.Count == 0 ? "[RAPPELS OK] échéances et libellés" : "[RAPPELS KO] " + string.Join(" ; ", bad));

            // Déclenchement : un rappel unique disparaît, un rappel quotidien passe au lendemain.
            var note = new Note { Text = "Test de rappel\nAcheter du pain", Left = 300, Top = 300, IsOpen = false };
            App.Notes.Notes.Insert(0, note);
            var t = DateTime.Now;
            App.Notes.SetReminder(note, t.AddMinutes(-1));
            int fired1 = App.Notes.CheckReminders(t);
            bool onceCleared = note.Reminder is null && !note.HasReminder;
            var due = Reminders.TruncateToMinute(t.AddMinutes(-5));
            App.Notes.SetReminder(note, due, ReminderRepeat.ChaqueJour);
            int fired2 = App.Notes.CheckReminders(t);
            bool advanced = note.Reminder == due.AddDays(1) && note.ReminderRepeat == ReminderRepeat.ChaqueJour;
            int fired3 = App.Notes.CheckReminders(t);
            // Jeu protégé au premier plan : la note attend volontairement la fin du jeu pour s'ouvrir.
            bool shown = note.IsOpen || App.Guard.BlockingGame() is not null;
            report.AppendLine(fired1 == 1 && onceCleared && fired2 == 1 && advanced && fired3 == 0 && shown
                ? "[RAPPELS OK] déclenchement, répétition, note ouverte"
                : $"[RAPPELS KO] déclenchés {fired1}/{fired2}/{fired3}, unique effacé {onceCleared}, quotidien avancé {advanced} ({note.Reminder:dd/MM HH:mm}), note ouverte {note.IsOpen}");

            // Captures : la note avec son bandeau de rappel, puis la fenêtre de choix précis.
            App.Notes.SetReminder(note, DateTime.Today.AddDays(1).AddHours(9), ReminderRepeat.JoursOuvres);
            await Settle();
            if (Application.Current.Windows.OfType<StickyNoteWindow>().FirstOrDefault() is { } w)
                Snap(w, Path.Combine(outDir, "note-rappel.png"));
            var dlg = new ReminderDialog(note);
            dlg.Show();
            await Settle();
            Snap(dlg, Path.Combine(outDir, "rappel-dialogue.png"));
            dlg.Close();
            App.Notes.Delete(note);
        }
        catch (Exception ex) { report.AppendLine($"[EXC] rappels : {ex}"); }
    }
}
