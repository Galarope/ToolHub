using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using ToolHub.Core;

namespace ToolHub.Features.ColorPicker;

public sealed record ColorFormatItem(string Name, string Value);

public sealed partial class ColorPickerViewModel : ObservableObject
{
    public ColorPickerSettings S => App.Settings.ColorPicker;

    [ObservableProperty] private Brush _currentBrush = Brushes.Transparent;
    [ObservableProperty] private List<ColorFormatItem> _formats = [];
    [ObservableProperty] private List<string> _shades = [];

    public void Show(Color c)
    {
        CurrentBrush = new SolidColorBrush(c);
        Formats =
        [
            new("HEX", ColorFormats.Hex(c)),
            new("RGB", ColorFormats.Rgb(c)),
            new("HSL", ColorFormats.Hsl(c)),
            new("HSV", ColorFormats.Hsv(c)),
            new("CMJN", ColorFormats.Cmyk(c)),
            new("WPF", $"#FF{c.R:X2}{c.G:X2}{c.B:X2}"),
        ];
        var (h, s, _) = ColorFormats.ToHsl(c);
        Shades = Enumerable.Range(1, 9).Select(i => ColorFormats.Hex(ColorFormats.FromHsl(h, s, i / 10.0))).ToList();
    }
}

public partial class ColorPickerPage : UserControl
{
    private readonly ColorPickerViewModel _vm = new();

    public ColorPickerPage()
    {
        InitializeComponent();
        DataContext = _vm;
        var first = _vm.S.History.FirstOrDefault();
        _vm.Show(first is not null && ColorFormats.TryParse(first, out var c) ? c : Color.FromRgb(59, 130, 246));
        App.ColorPicker.Picked += (_, col) => Dispatcher.BeginInvoke(() => _vm.Show(col));
    }

    private async void OnPick(object sender, RoutedEventArgs e)
    {
        App.Shell.WindowState = WindowState.Minimized;
        await Task.Delay(350);
        App.ColorPicker.Pick();
        App.Shell.ShowAndActivate();
    }

    private void OnCopyFormat(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is ColorFormatItem f) ImageUtil.CopyText(f.Value);
    }

    private void OnSwatch(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is string hex && ColorFormats.TryParse(hex, out var c))
        {
            _vm.Show(c);
            ImageUtil.CopyText(ColorFormats.ToText(c, _vm.S.CopyFormat));
        }
    }

    private void OnManual(object sender, RoutedEventArgs e)
    {
        var t = ManualBox.Text.Trim();
        if (t.StartsWith("rgb", StringComparison.OrdinalIgnoreCase))
        {
            var nums = new string(t.Where(ch => char.IsDigit(ch) || ch == ',').ToArray()).Split(',', StringSplitOptions.RemoveEmptyEntries);
            if (nums.Length >= 3 && byte.TryParse(nums[0], out var r) && byte.TryParse(nums[1], out var g) && byte.TryParse(nums[2], out var b))
            { _vm.Show(Color.FromRgb(r, g, b)); return; }
        }
        if (ColorFormats.TryParse(t, out var c)) _vm.Show(c);
    }

    private void OnManualKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) OnManual(sender, e);
    }

    private void OnClear(object sender, RoutedEventArgs e) => _vm.S.History.Clear();
}
