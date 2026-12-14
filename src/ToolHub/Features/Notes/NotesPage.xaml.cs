using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using ToolHub.Core;
using ToolHub.Features.Notes;

namespace ToolHub.Features.Notes
{
    public partial class NotesPage : UserControl
    {
        public NotesSettings S => App.Settings.Notes;
        private readonly ICollectionView _view;

        public NotesPage()
        {
            InitializeComponent();
            DataContext = this;
            _view = CollectionViewSource.GetDefaultView(App.Notes.Notes);
            NotesList.ItemsSource = _view;
            App.Notes.Notes.CollectionChanged += (_, _) => UpdateEmpty();
            UpdateEmpty();
        }

        private void UpdateEmpty() => EmptyText.Visibility = App.Notes.Notes.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        private void OnNew(object sender, RoutedEventArgs e) => App.Notes.CreateNote(atCursor: false);
        private void OnShowAll(object sender, RoutedEventArgs e) => App.Notes.ShowAll();
        private void OnHideAll(object sender, RoutedEventArgs e) => App.Notes.HideAll();

        private void OnSearch(object sender, TextChangedEventArgs e)
        {
            var q = SearchBox.Text.Trim();
            _view.Filter = q.Length == 0 ? null : o => o is Note n && n.Text.Contains(q, StringComparison.CurrentCultureIgnoreCase);
        }

        private void OnOpenNote(object sender, MouseButtonEventArgs e)
        {
            if (e.OriginalSource is DependencyObject d && FindParent<Button>(d) is not null) return;
            if ((sender as FrameworkElement)?.DataContext is Note n) App.Notes.Open(n, focus: true);
        }

        private void OnDeleteNote(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is not Note n) return;
            if (string.IsNullOrWhiteSpace(n.Text) || System.Windows.MessageBox.Show("Supprimer définitivement cette note ?", "ToolHub", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
                App.Notes.Delete(n);
            e.Handled = true;
        }

        private static T? FindParent<T>(DependencyObject d) where T : DependencyObject
        {
            while (d is not null)
            {
                if (d is T t) return t;
                d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
            }
            return null;
        }
    }
}

namespace ToolHub.Controls
{
    public sealed class NoteBrushConverter : IValueConverter
    {
        public static readonly NoteBrushConverter Background = new() { _fg = false };
        public static readonly NoteBrushConverter Foreground = new() { _fg = true };
        private bool _fg;

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            var name = value as string ?? "Jaune";
            if (_fg) return name == "Sombre" ? new SolidColorBrush(Color.FromRgb(235, 235, 240)) : new SolidColorBrush(Color.FromRgb(30, 30, 30));
            var (bg, _) = NoteColors.All.TryGetValue(name, out var c) ? c : NoteColors.All["Jaune"];
            return new BrushConverter().ConvertFromString(bg)!;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
    }
}
