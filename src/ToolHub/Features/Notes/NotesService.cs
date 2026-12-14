using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json.Serialization;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using ToolHub.Core;

namespace ToolHub.Features.Notes;

public sealed partial class Note : ObservableObject
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    [ObservableProperty] private string _text = "";
    [ObservableProperty] private string _color = "Jaune";
    [ObservableProperty] private bool _isOpen = true;
    [ObservableProperty] private bool _topmost = true;
    [ObservableProperty] private double _left = double.NaN;
    [ObservableProperty] private double _top = double.NaN;
    [ObservableProperty] private double _width = 280;
    [ObservableProperty] private double _height = 240;
    [ObservableProperty] private DateTime _created = DateTime.Now;
    [ObservableProperty] private DateTime _modified = DateTime.Now;
    /// <summary>Prochaine échéance du rappel (null : pas de rappel).</summary>
    [ObservableProperty] private DateTime? _reminder;
    [ObservableProperty] private ReminderRepeat _reminderRepeat;

    [JsonIgnore] public string Title => Text.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) is { } t ? (t.Length > 60 ? t[..60] + "…" : t) : "Note vide";
    [JsonIgnore] public string Preview => Text.Length > 260 ? Text[..260] + "…" : Text;
    [JsonIgnore] public string ModifiedLabel => "Modifiée le " + Modified.ToString("dd/MM/yyyy à HH:mm");
    [JsonIgnore] public bool HasReminder => Reminder is not null;
    [JsonIgnore] public string ReminderLabel => Reminders.Describe(Reminder, ReminderRepeat, DateTime.Now);

    partial void OnReminderChanged(DateTime? value) { OnPropertyChanged(nameof(HasReminder)); OnPropertyChanged(nameof(ReminderLabel)); }
    partial void OnReminderRepeatChanged(ReminderRepeat value) => OnPropertyChanged(nameof(ReminderLabel));

    /// <summary>Le libellé dit « aujourd'hui » ou « demain » : à rafraîchir quand la date change.</summary>
    public void RefreshReminderLabel() => OnPropertyChanged(nameof(ReminderLabel));

    partial void OnTextChanged(string value)
    {
        Modified = DateTime.Now;
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Preview));
        OnPropertyChanged(nameof(ModifiedLabel));
    }
}

public static class NoteColors
{
    /// <summary>Couleur de fond, couleur de l'en-tête.</summary>
    public static readonly Dictionary<string, (string bg, string header)> All = new()
    {
        ["Jaune"] = ("#FFF7D1", "#FFE88A"),
        ["Vert"] = ("#E3F6DF", "#BCE7B3"),
        ["Bleu"] = ("#DDEBFF", "#B4D2FF"),
        ["Rose"] = ("#FFE0EC", "#FFB8D2"),
        ["Violet"] = ("#EDE3FF", "#D3BFFF"),
        ["Gris"] = ("#ECECEC", "#D2D2D2"),
        ["Sombre"] = ("#2B2B30", "#3A3A42"),
    };
}

/// <summary>Calcul des échéances et libellés des rappels.</summary>
public static class Reminders
{
    private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");

    public static DateTime TruncateToMinute(DateTime d) => new(d.Year, d.Month, d.Day, d.Hour, d.Minute, 0, d.Kind);

    /// <summary>Première échéance strictement après <paramref name="now"/> (les échéances manquées ne sont rappelées qu'une fois).</summary>
    public static DateTime? Next(DateTime due, ReminderRepeat repeat, DateTime now)
    {
        if (repeat == ReminderRepeat.Jamais) return null;
        var anchor = due;
        var next = due;
        for (int k = 1; next <= now && k < 100_000; k++)
        {
            next = repeat switch
            {
                ReminderRepeat.ChaqueJour => next.AddDays(1),
                ReminderRepeat.ChaqueSemaine => next.AddDays(7),
                // Depuis l'échéance d'origine : un rappel du 31 revient le 30 ou le 28, puis de nouveau le 31.
                ReminderRepeat.ChaqueMois => anchor.AddMonths(k),
                _ => NextWorkday(next),
            };
        }
        return next;
    }

    private static DateTime NextWorkday(DateTime d)
    {
        do d = d.AddDays(1); while (d.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday);
        return d;
    }

    /// <summary>« aujourd'hui à 18:00 », « demain à 09:00 », « lundi à 09:00 », « le 24/12 à 10:30 ».</summary>
    public static string When(DateTime when, DateTime now)
    {
        int days = (when.Date - now.Date).Days;
        string day = days switch
        {
            0 => "aujourd'hui",
            1 => "demain",
            -1 => "hier",
            > 1 and < 7 => when.ToString("dddd", Fr),
            _ => when.Year == now.Year ? "le " + when.ToString("dd/MM") : "le " + when.ToString("dd/MM/yyyy"),
        };
        return $"{day} à {when:HH:mm}";
    }

    public static string Describe(DateTime? when, ReminderRepeat repeat, DateTime now)
    {
        if (when is not { } w) return "";
        string rep = repeat switch
        {
            ReminderRepeat.ChaqueJour => " · chaque jour",
            ReminderRepeat.JoursOuvres => " · du lundi au vendredi",
            ReminderRepeat.ChaqueSemaine => " · chaque semaine",
            ReminderRepeat.ChaqueMois => " · chaque mois",
            _ => "",
        };
        return "Rappel " + When(w, now) + rep;
    }

    /// <summary>Raccourcis proposés dans le menu des notes.</summary>
    public static List<(string label, DateTime when)> Presets(DateTime now)
    {
        var list = new List<(string, DateTime)>
        {
            ("Dans 10 minutes", TruncateToMinute(now.AddMinutes(10))),
            ("Dans 30 minutes", TruncateToMinute(now.AddMinutes(30))),
            ("Dans 1 heure", TruncateToMinute(now.AddHours(1))),
            ("Dans 3 heures", TruncateToMinute(now.AddHours(3))),
        };
        var evening = now.Date.AddHours(18);
        if (now < evening.AddMinutes(-30)) list.Add(("Ce soir à 18:00", evening));
        list.Add(("Demain à 09:00", now.Date.AddDays(1).AddHours(9)));
        int toMonday = ((int)DayOfWeek.Monday - (int)now.DayOfWeek + 7) % 7;
        if (toMonday <= 1) toMonday += 7; // demain lundi : déjà proposé
        list.Add(("Lundi prochain à 09:00", now.Date.AddDays(toMonday).AddHours(9)));
        return list;
    }
}

public sealed class NotesLibrary { public List<Note> Notes { get; set; } = []; }

public sealed class NotesService
{
    private const string FileName = "notes.json";
    private readonly Debouncer _saver;
    private readonly Dictionary<string, StickyNoteWindow> _windows = new();
    private bool _hiddenAll;
    private readonly DispatcherTimer _reminderTimer = new() { Interval = TimeSpan.FromSeconds(15) };
    /// <summary>Notes dont le rappel a sonné pendant un jeu protégé : elles s'ouvriront quand le jeu ne sera plus au premier plan.</summary>
    private readonly List<Note> _pendingOpen = [];
    private DateTime _labelsDate = DateTime.Today;

    public ObservableCollection<Note> Notes { get; }

    public NotesService()
    {
        Notes = new ObservableCollection<Note>(JsonStore.Load<NotesLibrary>(FileName).Notes);
        _saver = new Debouncer(TimeSpan.FromMilliseconds(700), () => JsonStore.Save(FileName, new NotesLibrary { Notes = Notes.ToList() }));
        foreach (var n in Notes) n.PropertyChanged += (_, _) => _saver.Trigger();
        Notes.CollectionChanged += (_, e) =>
        {
            if (e.NewItems != null) foreach (Note n in e.NewItems) n.PropertyChanged += (_, _) => _saver.Trigger();
            _saver.Trigger();
        };
    }

    public void SaveNow() => _saver.Flush();

    public void RestoreOpenNotes()
    {
        foreach (var n in Notes.Where(n => n.IsOpen)) Open(n);
    }

    public Note CreateNote(bool atCursor)
    {
        var n = new Note();
        if (atCursor)
        {
            Native.GetCursorPos(out var p);
            double physicalPerDip = System.Windows.Forms.Screen.PrimaryScreen!.Bounds.Width / System.Windows.SystemParameters.PrimaryScreenWidth;
            double scale = physicalPerDip > 0 ? 1 / physicalPerDip : 1;
            n.Left = p.X * scale - 20;
            n.Top = p.Y * scale - 20;
        }
        Notes.Insert(0, n);
        App.Stats.Add(StatKeys.NotesCreated);
        Open(n, focus: true);
        return n;
    }

    public void Open(Note n, bool focus = false)
    {
        n.IsOpen = true;
        if (!_windows.TryGetValue(n.Id, out var w))
        {
            w = new StickyNoteWindow(n);
            w.Closed += (_, _) => _windows.Remove(n.Id);
            _windows[n.Id] = w;
        }
        w.Show();
        if (focus) { w.Activate(); w.FocusText(); }
        _hiddenAll = false;
    }

    public void Close(Note n)
    {
        n.IsOpen = false;
        if (_windows.TryGetValue(n.Id, out var w)) w.Close();
    }

    public void Delete(Note n)
    {
        if (_windows.TryGetValue(n.Id, out var w)) w.Close();
        Notes.Remove(n);
    }

    /// <summary>Masque toutes les notes ouvertes, ou les réaffiche.</summary>
    public void ToggleAll()
    {
        var open = Notes.Where(n => n.IsOpen).ToList();
        if (open.Count == 0) { CreateNote(atCursor: true); return; }
        _hiddenAll = !_hiddenAll && _windows.Values.Any(w => w.IsVisible);
        foreach (var n in open)
        {
            if (_hiddenAll) { if (_windows.TryGetValue(n.Id, out var w)) w.Hide(); }
            else Open(n);
        }
    }

    public void ShowAll() { foreach (var n in Notes) Open(n); }
    public void HideAll() { foreach (var n in Notes.Where(n => n.IsOpen).ToList()) Close(n); }

    // ---------- Rappels ----------

    /// <summary>Vérifie les rappels régulièrement ; ceux manqués pendant que ToolHub était fermé sonnent tout de suite.</summary>
    public void StartReminders()
    {
        _reminderTimer.Tick += (_, _) => OnReminderTick();
        _reminderTimer.Start();
        CheckReminders(DateTime.Now);
    }

    public void SetReminder(Note n, DateTime? when, ReminderRepeat repeat = ReminderRepeat.Jamais)
    {
        n.ReminderRepeat = when is null ? ReminderRepeat.Jamais : repeat;
        n.Reminder = when is { } w ? Reminders.TruncateToMinute(w) : null;
        if (when is not null) Log.Info($"Rappel programmé : {n.Reminder:dd/MM/yyyy HH:mm} ({n.ReminderRepeat})");
    }

    private void OnReminderTick()
    {
        var now = DateTime.Now;
        if (now.Date != _labelsDate)
        {
            _labelsDate = now.Date;
            foreach (var n in Notes.Where(n => n.HasReminder)) n.RefreshReminderLabel();
        }
        if (_pendingOpen.Count > 0 && App.Guard.BlockingGame() is null)
        {
            foreach (var n in _pendingOpen.ToList()) if (Notes.Contains(n)) ShowReminderNote(n);
            _pendingOpen.Clear();
        }
        CheckReminders(now);
    }

    /// <summary>Déclenche les rappels arrivés à échéance ; retourne le nombre de rappels déclenchés.</summary>
    public int CheckReminders(DateTime now)
    {
        int fired = 0;
        foreach (var n in Notes.Where(n => n.Reminder is { } r && r <= now).ToList())
        {
            Fire(n, now);
            fired++;
        }
        return fired;
    }

    private void Fire(Note n, DateTime now)
    {
        var due = n.Reminder!.Value;
        var next = Reminders.Next(due, n.ReminderRepeat, now);
        if (next is null) n.ReminderRepeat = ReminderRepeat.Jamais;
        n.Reminder = next;
        App.Stats.Add(StatKeys.Reminders);
        Log.Info($"Rappel déclenché (prévu le {due:dd/MM/yyyy HH:mm})");

        // Le titre de la notification reprend la note ; le reste du texte suit, raccourci.
        var rest = string.Join(" ", n.Text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).Skip(1));
        if (rest.Length > 140) rest = rest[..140] + "…";
        var late = now - due > TimeSpan.FromMinutes(2) ? $"Prévu {Reminders.When(due, now)}. " : "";
        var msg = (late + rest).Trim();
        App.Tray.Notify("Rappel : " + n.Title, (msg.Length > 0 ? msg + "\n" : "") + "Cliquez pour ouvrir la note.", () => Open(n, focus: true), force: true);

        // Une fenêtre qui s'ouvre par-dessus un jeu plein écran peut le réduire : on attend que le jeu ne soit plus au premier plan.
        if (App.Guard.BlockingGame() is null) ShowReminderNote(n);
        else if (!_pendingOpen.Contains(n)) _pendingOpen.Add(n);
    }

    /// <summary>Affiche la note sans voler le focus et la fait clignoter.</summary>
    private void ShowReminderNote(Note n)
    {
        n.IsOpen = true;
        if (!_windows.TryGetValue(n.Id, out var w))
        {
            w = new StickyNoteWindow(n) { ShowActivated = false };
            w.Closed += (_, _) => _windows.Remove(n.Id);
            _windows[n.Id] = w;
        }
        w.Show();
        w.Attention();
        _hiddenAll = false;
    }
}
