using System.Globalization;
using System.Text;
using ToolHub.Core;
using Wpf.Ui.Controls;

namespace ToolHub.Features.Palette;

/// <summary>Une commande de la palette.</summary>
/// <param name="ScreenAction">Action qui agit sur l'écran (capture, pipette…) : on la lance une fois la palette disparue.</param>
public sealed record PaletteCommand(string Id, string Title, string Group, SymbolRegular Icon, Action Run, string Keywords = "", bool ScreenAction = false)
{
    public string Hotkey { get; init; } = "";
}

/// <summary>Recherche approximative : insensible aux accents et à la casse, avec un score par type de correspondance.</summary>
public static class PaletteMatcher
{
    public static string Normalize(string s)
    {
        var d = s.ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(d.Length);
        foreach (var ch in d)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark) continue;
            sb.Append(ch switch { 'œ' => 'o', 'æ' => 'a', '’' => '\'', _ => ch });
        }
        return sb.ToString();
    }

    /// <summary>Score d'un texte pour la requête (0 = pas de correspondance).</summary>
    public static double Score(string text, string query)
    {
        if (query.Length == 0) return 1;
        var t = Normalize(text);
        var q = Normalize(query).Trim();
        if (q.Length == 0) return 1;
        if (t.StartsWith(q, StringComparison.Ordinal)) return 100 - Math.Min(20, t.Length - q.Length) * 0.1;
        int idx = t.IndexOf(q, StringComparison.Ordinal);
        if (idx > 0 && !char.IsLetterOrDigit(t[idx - 1])) return 80;
        // Tous les mots de la requête en début de mot (« cap zon » → « Capturer une zone »).
        var words = q.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length > 1 && words.All(w => StartsWord(t, w))) return 70;
        if (idx >= 0) return 60;
        if (words.Length > 1 && words.All(w => t.Contains(w, StringComparison.Ordinal))) return 50;
        // Initiales (« cdz » → « Capture d'une zone »).
        var initials = new string(t.Where((c, i) => char.IsLetterOrDigit(c) && (i == 0 || !char.IsLetterOrDigit(t[i - 1]))).ToArray());
        if (q.Length >= 2 && initials.StartsWith(q.Replace(" ", ""), StringComparison.Ordinal)) return 45;
        // Sous-séquence : les lettres dans l'ordre.
        int j = 0, gaps = 0, last = -1;
        foreach (var c in q.Replace(" ", ""))
        {
            int k = t.IndexOf(c, last + 1);
            if (k < 0) return 0;
            if (last >= 0 && k != last + 1) gaps++;
            last = k; j++;
        }
        return Math.Max(5, 30 - gaps * 3);
    }

    private static bool StartsWord(string t, string w)
    {
        int i = 0;
        while ((i = t.IndexOf(w, i, StringComparison.Ordinal)) >= 0)
        {
            if (i == 0 || !char.IsLetterOrDigit(t[i - 1])) return true;
            i++;
        }
        return false;
    }

    public static double Score(PaletteCommand c, string query)
    {
        double title = Score(c.Title, query);
        double kw = 0;
        if (c.Keywords.Length > 0)
        {
            foreach (var k in c.Keywords.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                kw = Math.Max(kw, Score(k, query));
            kw = kw >= 60 ? kw * 0.75 : kw * 0.4; // un mot-clé compte moins que le titre
        }
        double group = Score(c.Group, query);
        group = group >= 60 ? group * 0.5 : 0;
        return Math.Max(title, Math.Max(kw, group));
    }

    /// <summary>Commandes triées pour la requête ; les plus utilisées passent devant à score égal.</summary>
    public static List<PaletteCommand> Rank(IEnumerable<PaletteCommand> commands, string query, IReadOnlyDictionary<string, int> usage)
    {
        double Boost(PaletteCommand c) => usage.TryGetValue(c.Id, out int n) ? Math.Min(12, Math.Log2(1 + n) * 3) : 0;
        if (string.IsNullOrWhiteSpace(query))
            return commands.Select((c, i) => (c, i)).OrderByDescending(x => x.c.Id == "open" ? 1000 : Boost(x.c)).ThenBy(x => x.i).Select(x => x.c).ToList();
        return commands
            .Select((c, i) => (c, i, s: Score(c, query)))
            .Where(x => x.s > 0)
            .OrderByDescending(x => x.s + (x.s >= 30 ? Boost(x.c) : 0))
            .ThenBy(x => x.i)
            .Select(x => x.c)
            .ToList();
    }
}

/// <summary>Toutes les commandes proposées, reconstruites à chaque ouverture (macros, états).</summary>
public static class PaletteCatalog
{
    public static List<PaletteCommand> Build()
    {
        var s = App.Settings;
        var list = new List<PaletteCommand>
        {
            new("open", "Ouvrir ToolHub", "ToolHub", SymbolRegular.Apps24, () => App.Shell.ShowAndActivate(), "fenetre,accueil") { Hotkey = App.HotkeyText("open") },
            new("capture.region", "Capturer une zone", "Captures", SymbolRegular.Screenshot24, () => App.Capture.CaptureRegion(), "screenshot,capture,ecran", true) { Hotkey = App.HotkeyText("capture.region") },
            new("capture.window", "Capturer la fenêtre active", "Captures", SymbolRegular.WindowNew24, () => App.Capture.CaptureActiveWindow(), "screenshot,capture", true) { Hotkey = App.HotkeyText("capture.window") },
            new("capture.full", "Capturer l'écran entier", "Captures", SymbolRegular.Desktop24, () => App.Capture.CaptureFullscreen(), "screenshot,capture", true) { Hotkey = App.HotkeyText("capture.full") },
            new("capture.video", App.Recorder.IsRecording ? "Arrêter l'enregistrement vidéo" : "Enregistrer une vidéo de l'écran", "Captures", SymbolRegular.Record24, () => _ = App.Recorder.ToggleAsync(), "video,enregistrer,record", true) { Hotkey = App.HotkeyText("capture.video") },
            new("capture.pin", "Épingler une zone à l'écran", "Captures", SymbolRegular.Pin24, () => App.Capture.PinRegion(), "pin,epingle,premier plan,flottante,reference", true) { Hotkey = App.HotkeyText("capture.pin") },
            new("ocr", "Copier le texte d'une zone (OCR)", "Écran", SymbolRegular.ScanText24, () => _ = App.Ocr.CaptureAndRecognizeAsync(), "ocr,texte,lire", true) { Hotkey = App.HotkeyText("ocr") },
            new("colorpicker", "Pipette : prendre une couleur", "Écran", SymbolRegular.Eyedropper24, () => App.ColorPicker.Pick(), "couleur,color,hex", true) { Hotkey = App.HotkeyText("colorpicker") },
            new("clipboard.popup", "Historique du presse-papiers", "Écran", SymbolRegular.ClipboardPaste24, () => App.ClipHistory.ShowPopup(), "copier,coller,clipboard", true) { Hotkey = App.HotkeyText("clipboard") },
            new("notes.new", "Nouvelle note", "Notes", SymbolRegular.NoteAdd24, () => App.Notes.CreateNote(atCursor: true), "post-it,memo") { Hotkey = App.HotkeyText("notes.new") },
            new("notes.toggle", "Afficher / masquer les notes", "Notes", SymbolRegular.Note24, () => App.Notes.ToggleAll(), "post-it") { Hotkey = App.HotkeyText("notes.toggle") },
            new("autoclicker.toggle", App.AutoClicker.IsRunning ? "Arrêter l'auto-clicker" : "Démarrer l'auto-clicker", "Automatisation", SymbolRegular.CursorClick24, () => App.AutoClicker.Toggle(fromUi: false), "clic,click", true) { Hotkey = App.HotkeyText("autoclicker") },
            new("clean.now", "Nettoyer maintenant", "Fichiers", SymbolRegular.Broom24, () => _ = App.Cleaner.CleanSelectedAsync(notify: true), "temp,cache,vider"),
            new("downloads.toggle", s.Downloads.Enabled ? "Désactiver le tri des téléchargements" : "Activer le tri des téléchargements", "Fichiers", SymbolRegular.ArrowDownload24, () => s.Downloads.Enabled = !s.Downloads.Enabled, "telechargements,trier"),
            new("updates.check", "Rechercher les mises à jour des logiciels", "Système", SymbolRegular.ArrowSync24, () => OpenPage("appupdates", p => (p as AppUpdates.AppUpdatesPage)?.StartCheck()), "winget,maj,update,logiciels"),
            new("power.page", "Programmer l'arrêt du PC…", "Système", SymbolRegular.Power24, () => OpenPage("powertimer"), "eteindre,shutdown,minuteur,timer,veille,redemarrer,arret"),
            new("power.30", "Arrêter le PC dans 30 minutes", "Système", SymbolRegular.Power24,
                () => App.PowerTimer.ScheduleIn(PowerAction.Arreter, TimeSpan.FromMinutes(30), s.PowerTimer.ForceClose, notify: true), "eteindre,shutdown,minuteur,timer"),
            new("power.60", "Arrêter le PC dans 1 heure", "Système", SymbolRegular.Power24,
                () => App.PowerTimer.ScheduleIn(PowerAction.Arreter, TimeSpan.FromHours(1), s.PowerTimer.ForceClose, notify: true), "eteindre,shutdown,minuteur,timer,60 minutes"),
            new("folder.captures", "Ouvrir le dossier des captures", "Dossiers", SymbolRegular.FolderOpen24, () => ShellUtil.OpenFolder(s.Capture.Folder), "screenshots"),
            new("folder.videos", "Ouvrir le dossier des vidéos", "Dossiers", SymbolRegular.FolderOpen24, () => ShellUtil.OpenFolder(s.Capture.VideoFolder), "enregistrements"),
        };

        if (App.PowerTimer.Summary is { } planned)
            list.Insert(1, new("power.cancel", "Annuler : " + planned, "Système", SymbolRegular.TimerOff24, () => App.PowerTimer.Cancel(), "annuler,arret,eteindre,shutdown,minuteur"));

        foreach (var m in App.Macros.Macros)
        {
            var macro = m;
            bool running = App.Macros.IsRunning(macro);
            list.Add(new("macro." + macro.Id, (running ? "Arrêter la macro « " : "Lancer la macro « ") + macro.Name + " »", "Macros", SymbolRegular.Keyboard24,
                () => App.Macros.Toggle(macro), "macro", true) { Hotkey = macro.Hotkey is { IsEmpty: false } h ? h.ToString() : "" });
        }

        foreach (var e in App.NavEntries)
        {
            var key = e.Key;
            list.Add(new("page." + key, e.Title, e.Group.Length > 0 ? "Page · " + e.Group : "Page", e.Icon, () => OpenPage(key), "ouvrir,page,outil"));
        }
        return list;
    }

    private static void OpenPage(string key, Action<object?>? then = null)
    {
        App.Shell.ShowAndActivate();
        App.Shell.Navigate(key);
        then?.Invoke(App.Shell.CurrentPage);
    }
}
