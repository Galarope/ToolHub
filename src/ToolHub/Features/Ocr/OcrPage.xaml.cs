using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using ToolHub.Core;

namespace ToolHub.Features.Ocr;

public partial class OcrPage : UserControl
{
    private sealed record LangItem(string Name, string Tag);

    public OcrSettings S => App.Settings.Ocr;
    public System.Collections.ObjectModel.ObservableCollection<OcrEntry> History => App.Ocr.History;

    public OcrPage()
    {
        InitializeComponent();
        DataContext = this;
        var items = new List<LangItem> { new("Langues de mon profil Windows", "") };
        try { items.AddRange(OcrService.AvailableLanguages.Select(l => new LangItem(l.NativeName, l.LanguageTag))); } catch { }
        LangBox.ItemsSource = items;
        LangBox.SelectedValue = S.Language;
        if (LangBox.SelectedIndex < 0) LangBox.SelectedIndex = 0;
        LangWarning.Visibility = items.Count <= 1 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnLangChanged(object sender, SelectionChangedEventArgs e)
    {
        if (LangBox.SelectedValue is string tag) S.Language = tag;
    }

    private async void OnCapture(object sender, RoutedEventArgs e)
    {
        App.Shell.WindowState = WindowState.Minimized;
        await Task.Delay(350);
        await App.Ocr.CaptureAndRecognizeAsync();
    }

    private async void OnFromFile(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = "Images|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff;*.webp" };
        if (dlg.ShowDialog() != true) return;
        try
        {
            var text = await App.Ocr.RecognizeFileAsync(dlg.FileName);
            if (string.IsNullOrWhiteSpace(text)) { App.Tray.Notify("Aucun texte détecté", ""); return; }
            ImageUtil.CopyText(text);
            App.Ocr.Add(text);
        }
        catch (Exception ex) { System.Windows.MessageBox.Show(ex.Message, "ToolHub", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    private void OnCopy(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is OcrEntry entry) ImageUtil.CopyText(entry.Text);
    }
}
