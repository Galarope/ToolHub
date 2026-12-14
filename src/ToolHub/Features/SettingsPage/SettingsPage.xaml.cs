using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using ToolHub.Core;

namespace ToolHub.Features.SettingsPage;

public sealed class HotkeyRow(HotkeyDef def) : ObservableObject
{
    public HotkeyDef Def { get; } = def;
    public Hotkey Hotkey
    {
        get => Def.Get();
        set
        {
            if (value.Equals(Def.Get())) return;
            Def.Set(value);
            OnPropertyChanged();
        }
    }
    public void Refresh() => OnPropertyChanged(nameof(Hotkey));
}

public partial class SettingsPage : UserControl, INavigationAware
{
    public GeneralSettings G => App.Settings.General;
    public List<HotkeyRow> Hotkeys { get; } = App.HotkeyDefs.Select(d => new HotkeyRow(d)).ToList();
    public string DataDir => AppPaths.DataDir;
    public string VersionText => $"ToolHub {typeof(App).Assembly.GetName().Version?.ToString(3)}  •  .NET {Environment.Version}";

    public SettingsPage()
    {
        InitializeComponent();
        DataContext = this;
    }

    public void OnNavigatedTo()
    {
        foreach (var r in Hotkeys) r.Refresh();
    }

    private void OnOpenData(object sender, RoutedEventArgs e) => Process.Start("explorer.exe", $"\"{AppPaths.DataDir}\"");

    private void OnOpenLog(object sender, RoutedEventArgs e)
    {
        if (File.Exists(AppPaths.LogFile)) Process.Start(new ProcessStartInfo(AppPaths.LogFile) { UseShellExecute = true });
        else Process.Start("explorer.exe", $"\"{AppPaths.LocalDir}\"");
    }

    private void OnResetStats(object sender, RoutedEventArgs e)
    {
        if (System.Windows.MessageBox.Show("Remettre toutes les statistiques à zéro ?", "ToolHub", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
            App.Stats.Reset();
    }
}
