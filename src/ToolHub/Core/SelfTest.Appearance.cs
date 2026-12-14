using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media;

namespace ToolHub.Core;

/// <summary>Test de la personnalisation : couleur d'accentuation, icônes en couleur, fond des fenêtres, menu, icône de notification.</summary>
internal static partial class SelfTest
{
    private static async Task TestMenuAndTray(string outDir, StringBuilder report)
    {
        try
        {
            var bad = new List<string>();
            var shell = App.Shell;
            int total = App.NavEntries.Count(e => e.Group != "");
            NavPrefs.Reset();

            // Favoris dans l'ordre choisi, retirés de leur catégorie.
            NavPrefs.SetFavorite("capture", true);
            NavPrefs.SetFavorite("pdftools", true);
            NavPrefs.MoveFavorite("pdftools", -1);
            var items = shell.MenuItems.ToList();
            if (items.Count < 2 || items[0].Key != "pdftools" || items[1].Key != "capture" || items[0].Section != MainWindow.FavoritesSection)
                bad.Add("favoris : " + string.Join(", ", items.Take(3).Select(i => $"{i.Key}/{i.Section}")));
            if (items.Count(i => i.Key == "capture") != 1) bad.Add("favori présent deux fois");

            // Masquer ; le tableau de bord ne se masque pas ; un favori réaffiche l'outil.
            NavPrefs.SetHidden("duplicates", true);
            NavPrefs.SetHidden("dashboard", true);
            items = shell.MenuItems.ToList();
            if (items.Any(i => i.Key == "duplicates")) bad.Add("outil masqué encore dans le menu");
            if (!items.Any(i => i.Key == "dashboard")) bad.Add("tableau de bord masqué");
            if (items.Count != total - 1) bad.Add($"{items.Count} entrées au lieu de {total - 1}");

            shell.Navigate("dashboard");
            await Settle();
            Snap(shell, Path.Combine(outDir, "menu-favoris.png"));

            App.Settings.General.CompactNav = true;
            await Settle();
            if (Math.Abs(shell.NavColumn.ActualWidth - 64) > 1) bad.Add($"menu compact large de {shell.NavColumn.ActualWidth:0}");
            Snap(shell, Path.Combine(outDir, "menu-compact.png"));

            NavPrefs.SetFavorite("duplicates", true);
            if (NavPrefs.IsHidden("duplicates")) bad.Add("favori resté masqué");
            NavPrefs.Reset();
            await Settle();
            if (shell.MenuItems.Count() != total || App.Settings.General.CompactNav) bad.Add("rétablissement du menu incomplet");

            report.AppendLine(bad.Count == 0 ? "[MENU OK] favoris ordonnés, outils masqués, mode compact, rétablir" : "[MENU KO] " + string.Join(" ; ", bad));

            // Icône de notification : pastille selon l'activité.
            var tbad = new List<string>();
            ((App)Application.Current).UpdateTrayState();
            if (App.Tray.Badge is not null) tbad.Add("pastille sans activité");
            App.Tray.SetBadge(TrayService.RecordingBadge);
            if (App.Tray.Badge != TrayService.RecordingBadge) tbad.Add("pastille vidéo non appliquée");
            App.Tray.SetBadge(TrayService.AutomationBadge);
            App.Tray.SetBadge(null);
            if (App.Tray.Badge is not null) tbad.Add("pastille non retirée");
            using (var s = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/toolhub.ico"))!.Stream)
            using (var big = new System.Drawing.Icon(s, 64, 64))
            {
                foreach (var (name, color) in new[] { ("rouge", TrayService.RecordingBadge), ("orange", TrayService.AutomationBadge) })
                {
                    using var ic = TrayService.MakeBadgeIcon(big, color);
                    using var bmp = ic.ToBitmap();
                    bmp.Save(Path.Combine(outDir, $"tray-{name}.png"), System.Drawing.Imaging.ImageFormat.Png);
                    Native.DestroyIcon(ic.Handle);
                }
            }
            report.AppendLine(tbad.Count == 0 ? "[ICONE OK] pastille ajoutée et retirée" : "[ICONE KO] " + string.Join(" ; ", tbad));
        }
        catch (Exception ex) { report.AppendLine($"[EXC] menu / icône : {ex}"); }
        finally { NavPrefs.Reset(); }
    }

    private static async Task TestAppearance(string outDir, StringBuilder report)
    {
        var g = App.Settings.General;
        var (theme, accent, colorful, backdrop) = (g.Theme, g.AccentColor, g.ColorfulIcons, g.Backdrop);
        try
        {
            var bad = new List<string>();
            Color Res(string key) => Application.Current.TryFindResource(key) is Color c ? c : default;

            g.Theme = ThemeMode.Sombre;
            g.AccentColor = "#E3008C";
            g.ColorfulIcons = true;
            g.Backdrop = BackdropKind.MicaTeinte;
            await Settle();
            if (Res("SystemAccentColor") != Color.FromRgb(0xE3, 0x00, 0x8C)) bad.Add($"accent {Res("SystemAccentColor")} au lieu de #E3008C");
            if (App.Shell.WindowBackdropType != Wpf.Ui.Controls.WindowBackdropType.Tabbed) bad.Add("fond " + App.Shell.WindowBackdropType);
            var files = ThemePalette.For("Fichiers").Color;
            if (files == ThemePalette.For("Écran").Color) bad.Add("catégories de la même couleur");
            App.Shell.Navigate("dashboard");
            await Settle();
            Snap(App.Shell, Path.Combine(outDir, "apparence-dashboard.png"));
            App.Shell.Navigate("settings");
            await Settle();
            Snap(App.Shell, Path.Combine(outDir, "apparence-parametres.png"));

            // Clair : couleurs plus foncées pour rester lisibles.
            g.Theme = ThemeMode.Clair;
            await Settle();
            if (ThemePalette.For("Fichiers").Color == files) bad.Add("couleur de catégorie inchangée en thème clair");
            App.Shell.Navigate("dashboard");
            await Settle();
            Snap(App.Shell, Path.Combine(outDir, "apparence-dashboard-clair.png"));

            // Sans couleur : les icônes reprennent la couleur du texte.
            g.ColorfulIcons = false;
            await Settle();
            if (ThemePalette.For("Fichiers").Color != ThemePalette.For("Écran").Color) bad.Add("icônes encore colorées une fois l'option coupée");

            // Retour à la couleur de Windows.
            g.AccentColor = "";
            await Settle();
            if (Res("SystemAccentColor") == Color.FromRgb(0xE3, 0x00, 0x8C)) bad.Add("accent personnalisé resté après retour à Windows");

            report.AppendLine(bad.Count == 0 ? "[APPARENCE OK] accent, fond, icônes en couleur, thème clair/sombre" : "[APPARENCE KO] " + string.Join(" ; ", bad));
        }
        catch (Exception ex) { report.AppendLine($"[EXC] apparence : {ex}"); }
        finally
        {
            (g.Theme, g.AccentColor, g.ColorfulIcons, g.Backdrop) = (theme, accent, colorful, backdrop);
            await Settle();
        }
    }
}
