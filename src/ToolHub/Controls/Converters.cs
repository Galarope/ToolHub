using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Markup;
using ToolHub.Core;

namespace ToolHub.Controls;

/// <summary>Fournit toutes les valeurs d'une énumération (pour un ComboBox).</summary>
public sealed class EnumValuesExtension(Type type) : MarkupExtension
{
    public Type Type { get; set; } = type;
    public override object ProvideValue(IServiceProvider serviceProvider) => Enum.GetValues(Type);
}

/// <summary>Libellés français des valeurs d'énumération.</summary>
public sealed class EnumLabelConverter : IValueConverter
{
    private static readonly Dictionary<string, string> Labels = new()
    {
        ["Systeme"] = "Système", ["Sombre"] = "Sombre", ["Clair"] = "Clair",
        ["Mica"] = "Mica (discret)", ["MicaTeinte"] = "Mica teinté (couleurs du fond d'écran)", ["Acrylique"] = "Acrylique (translucide)",
        ["Gauche"] = "Gauche", ["Droit"] = "Droit", ["Milieu"] = "Milieu",
        ["Simple"] = "Simple", ["Double"] = "Double",
        ["JusquaArret"] = "Jusqu'à l'arrêt", ["NombreDeClics"] = "Nombre de clics", ["Duree"] = "Durée",
        ["Curseur"] = "Position du curseur", ["Fixe"] = "Position fixe",
        ["Bascule"] = "Bascule (appui = marche/arrêt)", ["Maintenir"] = "Maintenir la touche",
        ["Aucun"] = "Aucun tri", ["ParJour"] = "Un dossier par jour", ["ParMois"] = "Un dossier par mois", ["ParAnnee"] = "Un dossier par année",
        ["Png"] = "PNG", ["Jpg"] = "JPG", ["Mp4"] = "MP4", ["Gif"] = "GIF", ["WebM"] = "WebM", ["Mkv"] = "MKV",
        ["EcranActif"] = "Écran sous le curseur", ["TousLesEcrans"] = "Tous les écrans",
        ["SansSon"] = "Sans son", ["SonDuPc"] = "Son du PC", ["Micro"] = "Micro", ["SonDuPcEtMicro"] = "Son du PC + micro",
        ["Annoter"] = "Ouvrir l'éditeur (annoter)", ["AfficherDansLeDossier"] = "Afficher dans le dossier", ["OuvrirLImage"] = "Ouvrir l'image", ["Epingler"] = "Épingler à l'écran",
        ["Jamais"] = "Une seule fois", ["ChaqueJour"] = "Chaque jour", ["JoursOuvres"] = "Du lundi au vendredi", ["ChaqueSemaine"] = "Chaque semaine", ["ChaqueMois"] = "Chaque mois",
        ["UneFois"] = "Une fois", ["PlusieursFois"] = "Plusieurs fois", ["EnBoucle"] = "En boucle",
        ["Hex"] = "HEX (#RRGGBB)", ["Rgb"] = "RGB (r, g, b)", ["Hsl"] = "HSL (h, s%, l%)",
        ["Mp3"] = "MP3", ["M4a"] = "M4A (AAC)", ["Wav"] = "WAV (sans perte)",
        ["Inchangee"] = "Inchangée", ["Minuscules"] = "minuscules", ["Majuscules"] = "MAJUSCULES", ["Titre"] = "Première Lettre En Majuscule",
        ["Inchangees"] = "Images inchangées", ["Standard150"] = "Images réduites (150 ppp)", ["Ecran96"] = "Images très réduites (96 ppp, écran)",
        ["UneParPage"] = "Un fichier par page", ["ParGroupes"] = "Par groupes de pages", ["Plages"] = "Selon des plages (1-3, 4-6…)",
        ["Arreter"] = "Arrêter le PC", ["Redemarrer"] = "Redémarrer le PC", ["Veille"] = "Mettre en veille", ["VeilleProlongee"] = "Veille prolongée",
        ["OrdreAjout"] = "Ordre d'ajout", ["Nom"] = "Nom", ["DatePriseDeVue"] = "Date de prise de vue", ["DateModification"] = "Date de modification", ["Taille"] = "Taille",
    };

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is null ? "" : Labels.TryGetValue(value.ToString()!, out var l) ? l : value.ToString()!;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>Visible si la valeur (enum ou texte) vaut le paramètre. Paramètre « !X » : visible si différent. « A|B » : l'un ou l'autre.</summary>
public sealed class EqualsToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var p = parameter?.ToString() ?? "";
        bool negate = p.StartsWith('!');
        if (negate) p = p[1..];
        bool eq = p.Split('|').Contains(value?.ToString());
        return eq ^ negate ? Visibility.Visible : Visibility.Collapsed;
    }
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

public sealed class BoolToVisibilityConverter : IValueConverter
{
    public bool Invert { get; set; }
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => (value is true) ^ Invert ? Visibility.Visible : Visibility.Collapsed;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => value is Visibility.Visible ^ Invert;
}

public sealed class NullToVisibilityConverter : IValueConverter
{
    public bool Invert { get; set; }
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        bool has = value is not null && (value is not string s || s.Length > 0) && (value is not int i || i != 0);
        return has ^ Invert ? Visibility.Visible : Visibility.Collapsed;
    }
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

public sealed class InverseBoolConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value is not true;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => value is not true;
}

public sealed class BytesConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value switch { long l => Format.Bytes(l), int i => Format.Bytes(i), double d => Format.Bytes((long)d), _ => "" };
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>Convertit un int en double? (pour les NumberBox de WPF-UI).</summary>
public sealed class IntToNullableDoubleConverter : IValueConverter
{
    public object? Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is int i ? (double?)i : null;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => value is double d ? (int)Math.Round(d) : 0;
}

/// <summary>Largeur proportionnelle (barres) : valeur entre 0 et 1 multipliée par le paramètre.</summary>
public sealed class FractionToWidthConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        double max = double.TryParse(parameter?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var m) ? m : 100;
        return value is double d ? Math.Max(1, Math.Clamp(d, 0, 1) * max) : 1.0;
    }
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

public sealed class ColorToBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        try
        {
            if (value is string s && s.Length > 0) return new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(s));
            if (value is System.Windows.Media.Color c) return new System.Windows.Media.SolidColorBrush(c);
        }
        catch { }
        return System.Windows.Media.Brushes.Transparent;
    }
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}
