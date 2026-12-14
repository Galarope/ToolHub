using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Wpf.Ui.Controls;
using Button = System.Windows.Controls.Button;
using TextBox = System.Windows.Controls.TextBox;
using TextBlock = System.Windows.Controls.TextBlock;

namespace ToolHub.Features.Notes;

/// <summary>Note flottante façon post-it : déplaçable, redimensionnable, épinglable au premier plan.</summary>
public sealed class StickyNoteWindow : Window
{
    private readonly Note _note;
    private readonly TextBox _text;
    private readonly Border _header, _body, _reminderBar;
    private readonly Button _pinBtn, _bellBtn;
    private readonly TextBlock _reminderText = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };

    public StickyNoteWindow(Note note)
    {
        _note = note;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.CanResizeWithGrip;
        ShowInTaskbar = false;
        MinWidth = 180; MinHeight = 120;
        Width = note.Width; Height = note.Height;
        Topmost = note.Topmost;
        if (!double.IsNaN(note.Left) && !double.IsNaN(note.Top))
        {
            Left = note.Left; Top = note.Top;
            WindowStartupLocation = WindowStartupLocation.Manual;
            EnsureVisible();
        }
        else WindowStartupLocation = WindowStartupLocation.CenterScreen;

        _text = new TextBox
        {
            Text = note.Text, AcceptsReturn = true, AcceptsTab = true, TextWrapping = TextWrapping.Wrap,
            BorderThickness = new Thickness(0), Background = Brushes.Transparent, FontSize = 14,
            FontFamily = new FontFamily("Segoe UI"), Padding = new Thickness(10, 6, 10, 10),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Style = null,
        };
        _text.TextChanged += (_, _) => _note.Text = _text.Text;

        var newBtn = HeaderButton(SymbolRegular.Add24, "Nouvelle note", (_, _) => App.Notes.CreateNote(atCursor: true));
        _bellBtn = HeaderButton(SymbolRegular.Alert24, "Rappel", (s, _) => ShowReminderMenu((Button)s!));
        var colorBtn = HeaderButton(SymbolRegular.Color24, "Couleur", (s, _) => ShowColorMenu((Button)s!));
        _pinBtn = HeaderButton(SymbolRegular.Pin24, "", (_, _) => { _note.Topmost = !_note.Topmost; Topmost = _note.Topmost; UpdatePin(); });
        var menuBtn = HeaderButton(SymbolRegular.MoreHorizontal24, "Plus", (s, _) => ShowMoreMenu((Button)s!));
        var closeBtn = HeaderButton(SymbolRegular.Dismiss24, "Fermer (la note est conservée)", (_, _) => App.Notes.Close(_note));

        var left = new StackPanel { Orientation = Orientation.Horizontal };
        left.Children.Add(newBtn);
        var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        right.Children.Add(_bellBtn); right.Children.Add(colorBtn); right.Children.Add(_pinBtn); right.Children.Add(menuBtn); right.Children.Add(closeBtn);
        var headerGrid = new Grid();
        headerGrid.Children.Add(left);
        headerGrid.Children.Add(right);

        _header = new Border { Height = 32, CornerRadius = new CornerRadius(8, 8, 0, 0), Child = headerGrid, Padding = new Thickness(4, 0, 4, 0) };
        _header.MouseLeftButtonDown += (_, e) => { if (e.ClickCount == 1) DragMove(); };

        // Bandeau du rappel, sous l'en-tête : un clic ouvre le menu des rappels.
        var bellIcon = new SymbolIcon(SymbolRegular.Alert24) { FontSize = 13, Filled = true, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
        var barContent = new DockPanel();
        DockPanel.SetDock(bellIcon, Dock.Left);
        barContent.Children.Add(bellIcon);
        barContent.Children.Add(_reminderText);
        _reminderBar = new Border
        {
            Padding = new Thickness(10, 4, 10, 4), Cursor = Cursors.Hand, Child = barContent, Background = Brushes.Transparent,
            BorderThickness = new Thickness(0, 0, 0, 1), ToolTip = "Modifier ou supprimer le rappel",
        };
        _reminderBar.MouseLeftButtonUp += (_, _) => ShowReminderMenu(_reminderBar);

        var dock = new DockPanel();
        DockPanel.SetDock(_header, Dock.Top);
        DockPanel.SetDock(_reminderBar, Dock.Top);
        dock.Children.Add(_header);
        dock.Children.Add(_reminderBar);
        dock.Children.Add(_text);

        _body = new Border
        {
            CornerRadius = new CornerRadius(8), Child = dock, Margin = new Thickness(8),
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 14, ShadowDepth = 2, Opacity = 0.3 },
        };
        Content = _body;

        ApplyColor();
        UpdatePin();
        UpdateReminder();
        _note.PropertyChanged += OnNoteChanged;
        Closed += (_, _) => _note.PropertyChanged -= OnNoteChanged;

        LocationChanged += (_, _) => { _note.Left = Left; _note.Top = Top; };
        SizeChanged += (_, _) => { _note.Width = Width; _note.Height = Height; };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.N && Keyboard.Modifiers == ModifierKeys.Control) { App.Notes.CreateNote(atCursor: true); e.Handled = true; }
            if (e.Key == Key.W && Keyboard.Modifiers == ModifierKeys.Control) { App.Notes.Close(_note); e.Handled = true; }
        };
    }

    public void FocusText() => Dispatcher.BeginInvoke(() => { _text.Focus(); _text.CaretIndex = _text.Text.Length; });

    private void OnNoteChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(Note.Reminder) or nameof(Note.ReminderLabel)) UpdateReminder();
    }

    private void UpdateReminder()
    {
        bool has = _note.HasReminder;
        _reminderBar.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
        _reminderText.Text = _note.ReminderLabel;
        _bellBtn.Content = new SymbolIcon(has ? SymbolRegular.AlertOn24 : SymbolRegular.Alert24) { FontSize = 15, Filled = has };
        _bellBtn.ToolTip = has ? _note.ReminderLabel : "Ajouter un rappel";
    }

    /// <summary>Attire l'attention quand le rappel sonne : premier plan quelques secondes et en-tête qui clignote.</summary>
    public void Attention()
    {
        Topmost = true;
        var blink = new System.Windows.Media.Animation.DoubleAnimation(1, 0.35, TimeSpan.FromMilliseconds(380))
        {
            AutoReverse = true, RepeatBehavior = new System.Windows.Media.Animation.RepeatBehavior(5),
        };
        blink.Completed += (_, _) => Topmost = _note.Topmost;
        _header.BeginAnimation(OpacityProperty, blink);
    }

    private void ShowReminderMenu(FrameworkElement anchor)
    {
        var menu = new ContextMenu { PlacementTarget = anchor, Placement = PlacementMode.Bottom };
        var now = DateTime.Now;
        if (_note.HasReminder)
        {
            menu.Items.Add(new System.Windows.Controls.MenuItem { Header = _note.ReminderLabel, IsEnabled = false, Icon = new SymbolIcon(SymbolRegular.AlertOn24) });
            var clear = new System.Windows.Controls.MenuItem { Header = "Supprimer le rappel", Icon = new SymbolIcon(SymbolRegular.AlertOff24) };
            clear.Click += (_, _) => App.Notes.SetReminder(_note, null);
            menu.Items.Add(clear);
            menu.Items.Add(new Separator());
        }
        foreach (var (label, when) in Reminders.Presets(now))
        {
            var item = new System.Windows.Controls.MenuItem { Header = label, InputGestureText = Reminders.When(when, now) };
            item.Click += (_, _) => App.Notes.SetReminder(_note, when);
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        var custom = new System.Windows.Controls.MenuItem { Header = "Date, heure et répétition…", Icon = new SymbolIcon(SymbolRegular.CalendarLtr24) };
        custom.Click += (_, _) =>
        {
            var dlg = new ReminderDialog(_note) { Owner = this };
            if (dlg.ShowDialog() == true) App.Notes.SetReminder(_note, dlg.When, dlg.Repeat);
        };
        menu.Items.Add(custom);
        menu.IsOpen = true;
    }

    private Button HeaderButton(SymbolRegular icon, string tip, RoutedEventHandler click)
    {
        var b = new Button
        {
            Content = new SymbolIcon(icon) { FontSize = 15 }, ToolTip = tip, Width = 28, Height = 26, Padding = new Thickness(0),
            Background = Brushes.Transparent, BorderThickness = new Thickness(0), Cursor = Cursors.Hand, Focusable = false,
            Template = ButtonTemplate(),
        };
        b.Click += click;
        return b;
    }

    private static ControlTemplate ButtonTemplate()
    {
        var t = new ControlTemplate(typeof(Button));
        var border = new FrameworkElementFactory(typeof(Border));
        border.Name = "Bd";
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(4));
        border.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        var cp = new FrameworkElementFactory(typeof(ContentPresenter));
        cp.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        cp.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(cp);
        t.VisualTree = border;
        var hover = new Trigger { Property = IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Border.BackgroundProperty, new SolidColorBrush(Color.FromArgb(40, 0, 0, 0)), "Bd"));
        t.Triggers.Add(hover);
        return t;
    }

    private void ApplyColor()
    {
        var (bg, header) = NoteColors.All.TryGetValue(_note.Color, out var c) ? c : NoteColors.All["Jaune"];
        var bgBrush = (SolidColorBrush)new BrushConverter().ConvertFromString(bg)!;
        _body.Background = bgBrush;
        _header.Background = (SolidColorBrush)new BrushConverter().ConvertFromString(header)!;
        bool dark = _note.Color == "Sombre";
        var fg = dark ? new SolidColorBrush(Color.FromRgb(235, 235, 240)) : new SolidColorBrush(Color.FromRgb(30, 30, 30));
        _text.Foreground = fg;
        _text.CaretBrush = fg;
        System.Windows.Documents.TextElement.SetForeground(_header, fg);
        System.Windows.Documents.TextElement.SetForeground(_reminderBar, fg);
        _reminderBar.BorderBrush = _header.Background;
    }

    private void UpdatePin()
    {
        _pinBtn.Content = new SymbolIcon(_note.Topmost ? SymbolRegular.Pin24 : SymbolRegular.PinOff24) { FontSize = 15, Filled = _note.Topmost };
        _pinBtn.ToolTip = _note.Topmost ? "Toujours au premier plan (cliquer pour désactiver)" : "Garder au premier plan";
    }

    private void ShowColorMenu(Button anchor)
    {
        var menu = new ContextMenu { PlacementTarget = anchor, Placement = PlacementMode.Bottom };
        foreach (var (name, (bg, _)) in NoteColors.All)
        {
            var item = new System.Windows.Controls.MenuItem
            {
                Header = name,
                Icon = new Border { Width = 14, Height = 14, CornerRadius = new CornerRadius(7), Background = (Brush)new BrushConverter().ConvertFromString(bg)!, BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1) },
                IsCheckable = true, IsChecked = _note.Color == name,
            };
            item.Click += (_, _) => { _note.Color = name; ApplyColor(); };
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    private void ShowMoreMenu(Button anchor)
    {
        var menu = new ContextMenu { PlacementTarget = anchor, Placement = PlacementMode.Bottom };
        var copy = new System.Windows.Controls.MenuItem { Header = "Copier le texte", Icon = new SymbolIcon(SymbolRegular.Copy24) };
        copy.Click += (_, _) => Core.ImageUtil.CopyText(_note.Text);
        var hub = new System.Windows.Controls.MenuItem { Header = "Toutes les notes…", Icon = new SymbolIcon(SymbolRegular.Note24) };
        hub.Click += (_, _) => { App.Shell.ShowAndActivate(); App.Shell.Navigate("notes"); };
        var del = new System.Windows.Controls.MenuItem { Header = "Supprimer la note", Icon = new SymbolIcon(SymbolRegular.Delete24) };
        del.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(_note.Text) || System.Windows.MessageBox.Show(this, "Supprimer définitivement cette note ?", "ToolHub", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
                App.Notes.Delete(_note);
        };
        menu.Items.Add(copy); menu.Items.Add(hub); menu.Items.Add(new Separator()); menu.Items.Add(del);
        menu.IsOpen = true;
    }

    /// <summary>Ramène la note à l'écran si son ancien emplacement n'existe plus (écran débranché).</summary>
    private void EnsureVisible()
    {
        var vs = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        if (!vs.IntersectsWith(new Rect(Left, Top, Math.Max(60, Width), 40)))
        {
            Left = SystemParameters.WorkArea.Left + 80;
            Top = SystemParameters.WorkArea.Top + 80;
        }
    }
}
