using System.Windows;
using ToolHub.Core;
using Wpf.Ui.Controls;

namespace ToolHub.Features.Notes;

/// <summary>Choix précis d'un rappel : date, heure et répétition.</summary>
public partial class ReminderDialog : FluentWindow
{
    public DateTime When { get; private set; }
    public ReminderRepeat Repeat { get; private set; }

    public ReminderDialog(Note note)
    {
        InitializeComponent();
        WindowBackdropType = App.Backdrop;
        Wpf.Ui.Appearance.ApplicationThemeManager.Apply(this);

        var now = DateTime.Now;
        // Par défaut : le rappel actuel, sinon dans une heure, arrondi aux 5 minutes suivantes.
        var start = note.Reminder ?? Reminders.TruncateToMinute(now.AddHours(1));
        if (note.Reminder is null) start = start.AddMinutes((5 - start.Minute % 5) % 5);

        NoteTitle.Text = note.Title;
        DateBox.DisplayDateStart = now.Date;
        DateBox.SelectedDate = start.Date;
        for (int h = 0; h < 24; h++) HourBox.Items.Add(h.ToString("00"));
        var minutes = Enumerable.Range(0, 12).Select(i => i * 5).ToList();
        if (!minutes.Contains(start.Minute)) { minutes.Add(start.Minute); minutes.Sort(); }
        foreach (var m in minutes) MinuteBox.Items.Add(m.ToString("00"));
        HourBox.SelectedItem = start.Hour.ToString("00");
        MinuteBox.SelectedItem = start.Minute.ToString("00");
        RepeatBox.ItemsSource = Enum.GetValues<ReminderRepeat>();
        RepeatBox.SelectedItem = note.HasReminder ? note.ReminderRepeat : ReminderRepeat.Jamais;
        UpdateSummary();
    }

    private DateTime? Selected()
    {
        if (DateBox.SelectedDate is not { } d || HourBox.SelectedItem is not string h || MinuteBox.SelectedItem is not string m) return null;
        return d.Date.AddHours(int.Parse(h)).AddMinutes(int.Parse(m));
    }

    private ReminderRepeat SelectedRepeat => RepeatBox.SelectedItem is ReminderRepeat r ? r : ReminderRepeat.Jamais;

    /// <summary>Moment retenu : une date passée avec répétition donne la prochaine occurrence.</summary>
    private DateTime? Resolve(DateTime now)
    {
        if (Selected() is not { } w) return null;
        if (w > now) return w;
        return Reminders.Next(w, SelectedRepeat, now);
    }

    private void OnChanged(object sender, RoutedEventArgs e)
    {
        if (IsInitialized) UpdateSummary();
    }

    private void UpdateSummary()
    {
        if (Summary is null || RepeatBox is null) return;
        var now = DateTime.Now;
        ErrorText.Visibility = Visibility.Collapsed;
        Summary.Text = Selected() is null ? "Choisissez une date et une heure."
            : Resolve(now) is { } w ? Reminders.Describe(w, SelectedRepeat, now)
            : "Ce moment est déjà passé.";
    }

    private void OnOk(object sender, RoutedEventArgs e)
    {
        var now = DateTime.Now;
        if (Selected() is null) { ShowError("Choisissez une date et une heure."); return; }
        if (Resolve(now) is not { } w) { ShowError("Ce moment est déjà passé : choisissez une date future ou une répétition."); return; }
        When = w;
        Repeat = SelectedRepeat;
        DialogResult = true;
    }

    private void ShowError(string msg)
    {
        ErrorText.Text = msg;
        ErrorText.Visibility = Visibility.Visible;
    }
}
