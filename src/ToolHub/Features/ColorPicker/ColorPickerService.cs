using System.Globalization;
using System.Windows.Media;
using ToolHub.Core;

namespace ToolHub.Features.ColorPicker;

public sealed class ColorPickerService(ColorPickerSettings settings)
{
    public event EventHandler<Color>? Picked;
    private bool _busy;

    public void Pick()
    {
        if (_busy) return;
        _busy = true;
        try
        {
            var r = SelectionOverlay.Pick(PickMode.Color);
            if (r is null) return;
            var c = r.Color;
            var hex = ColorFormats.Hex(c);
            ImageUtil.CopyText(ColorFormats.ToText(c, settings.CopyFormat));
            settings.History.Remove(hex);
            settings.History.Insert(0, hex);
            while (settings.History.Count > 40) settings.History.RemoveAt(settings.History.Count - 1);
            App.Stats.Add(StatKeys.Colors);
            Picked?.Invoke(this, c);
            App.Tray.Notify($"Couleur copiée : {ColorFormats.ToText(c, settings.CopyFormat)}", $"{ColorFormats.Rgb(c)}  •  {ColorFormats.Hsl(c)}");
        }
        finally { _busy = false; }
    }
}

public static class ColorFormats
{
    public static string Hex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";
    public static string Rgb(Color c) => $"rgb({c.R}, {c.G}, {c.B})";

    public static string Hsl(Color c)
    {
        var (h, s, l) = ToHsl(c);
        return $"hsl({h:0}, {s * 100:0}%, {l * 100:0}%)";
    }

    public static string Hsv(Color c)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), d = max - min;
        double h = Hue(r, g, b, max, d);
        double s = max == 0 ? 0 : d / max;
        return $"hsv({h:0}, {s * 100:0}%, {max * 100:0}%)";
    }

    public static string Cmyk(Color c)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
        double k = 1 - Math.Max(r, Math.Max(g, b));
        if (k >= 1) return "cmyk(0%, 0%, 0%, 100%)";
        double cy = (1 - r - k) / (1 - k), m = (1 - g - k) / (1 - k), y = (1 - b - k) / (1 - k);
        return string.Format(CultureInfo.InvariantCulture, "cmyk({0:0}%, {1:0}%, {2:0}%, {3:0}%)", cy * 100, m * 100, y * 100, k * 100);
    }

    public static string ToText(Color c, ColorFormat f) => f switch
    {
        ColorFormat.Rgb => Rgb(c),
        ColorFormat.Hsl => Hsl(c),
        _ => Hex(c),
    };

    public static (double h, double s, double l) ToHsl(Color c)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), d = max - min;
        double l = (max + min) / 2;
        double s = d == 0 ? 0 : d / (1 - Math.Abs(2 * l - 1));
        return (Hue(r, g, b, max, d), s, l);
    }

    private static double Hue(double r, double g, double b, double max, double d)
    {
        if (d == 0) return 0;
        double h = max == r ? ((g - b) / d) % 6 : max == g ? (b - r) / d + 2 : (r - g) / d + 4;
        h *= 60;
        return h < 0 ? h + 360 : h;
    }

    public static Color FromHsl(double h, double s, double l)
    {
        double c = (1 - Math.Abs(2 * l - 1)) * s, x = c * (1 - Math.Abs(h / 60 % 2 - 1)), m = l - c / 2;
        (double r, double g, double b) = h switch
        {
            < 60 => (c, x, 0.0), < 120 => (x, c, 0.0), < 180 => (0.0, c, x),
            < 240 => (0.0, x, c), < 300 => (x, 0.0, c), _ => (c, 0.0, x),
        };
        return Color.FromRgb((byte)Math.Round((r + m) * 255), (byte)Math.Round((g + m) * 255), (byte)Math.Round((b + m) * 255));
    }

    public static bool TryParse(string text, out Color c)
    {
        c = default;
        try
        {
            var t = text.Trim();
            if (!t.StartsWith('#') && t.Length is 6 or 8 && t.All(Uri.IsHexDigit)) t = "#" + t;
            c = (Color)ColorConverter.ConvertFromString(t);
            return true;
        }
        catch { return false; }
    }
}
