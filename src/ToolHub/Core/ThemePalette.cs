using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using Wpf.Ui.Appearance;

namespace ToolHub.Core;

/// <summary>
/// Couleurs de personnalisation : teintes d'accentuation proposées et couleur de chaque catégorie d'outils.
/// Les pinceaux des catégories sont partagés et modifiés sur place : changer de thème les met à jour partout.
/// </summary>
public static class ThemePalette
{
    /// <summary>Teintes d'accentuation proposées dans les paramètres.</summary>
    public static readonly (string Name, string Hex)[] Accents =
    [
        ("Bleu", "#0078D4"), ("Indigo", "#4F5BD5"), ("Violet", "#8764B8"), ("Orchidée", "#B146C2"),
        ("Rose", "#E3008C"), ("Rouge", "#D13438"), ("Orange", "#F7630C"), ("Or", "#C19C00"),
        ("Vert", "#10893E"), ("Menthe", "#00B294"), ("Turquoise", "#0099BC"), ("Graphite", "#68768A"),
    ];

    /// <summary>Couleur de chaque groupe de la navigation (thème sombre, thème clair).</summary>
    private static readonly Dictionary<string, (string dark, string light)> Categories = new()
    {
        ["Accueil"] = ("#B4A7FF", "#6A4FC8"),
        ["Automatisation"] = ("#FFB86B", "#C45A00"),
        ["Écran"] = ("#7CC4FF", "#0063B1"),
        ["Fichiers"] = ("#7DD87A", "#1E7B1E"),
        ["Images, PDF & vidéo"] = ("#FF8FB8", "#C2185B"),
        ["Système"] = ("#5FD4D0", "#00787A"),
    };

    public enum Variant { Icon, Tint }

    private static readonly Dictionary<(string, Variant), SolidColorBrush> Brushes = new();

    /// <summary>Après chaque changement de thème, d'accent ou d'option de couleur.</summary>
    public static event EventHandler? Changed;

    /// <summary>Pinceau d'une catégorie ; une catégorie inconnue (Paramètres…) garde la couleur du texte.</summary>
    public static SolidColorBrush For(string category, Variant variant = Variant.Icon)
    {
        if (!Brushes.TryGetValue((category, variant), out var b))
        {
            b = new SolidColorBrush(ColorOf(category, variant));
            Brushes[(category, variant)] = b;
        }
        return b;
    }

    public static void Refresh()
    {
        foreach (var ((cat, v), b) in Brushes) b.Color = ColorOf(cat, v);
        Changed?.Invoke(null, EventArgs.Empty);
    }

    private static Color ColorOf(string category, Variant variant)
    {
        bool dark = ApplicationThemeManager.GetAppTheme() != ApplicationTheme.Light;
        Color c;
        if (App.Settings?.General.ColorfulIcons != false && Categories.TryGetValue(category, out var pair))
            c = Parse(dark ? pair.dark : pair.light);
        else
        {
            // Sans couleur : celle du texte (icônes) ou un gris léger (pastilles).
            var key = variant == Variant.Icon ? "TextFillColorPrimary" : "TextFillColorSecondary";
            c = Application.Current?.TryFindResource(key) is Color t ? t : (dark ? Colors.White : Colors.Black);
        }
        if (variant == Variant.Tint) c.A = (byte)(dark ? 0x30 : 0x22);
        return c;
    }

    private static Color Parse(string hex) => (Color)ColorConverter.ConvertFromString(hex);

    /// <summary>« #RRGGBB » (ou « RRGGBB ») vers une couleur opaque.</summary>
    public static bool TryParse(string? text, out Color color)
    {
        color = default;
        var s = text?.Trim().TrimStart('#') ?? "";
        if (s.Length != 6 || !int.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int v)) return false;
        color = Color.FromRgb((byte)(v >> 16), (byte)(v >> 8), (byte)v);
        return true;
    }

    public static string ToHex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";
}

/// <summary>Nom de catégorie → pinceau de couleur (ConverterParameter « Tint » pour la pastille de fond).</summary>
public sealed class CategoryBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => ThemePalette.For(value as string ?? "", parameter as string == "Tint" ? ThemePalette.Variant.Tint : ThemePalette.Variant.Icon);

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}
