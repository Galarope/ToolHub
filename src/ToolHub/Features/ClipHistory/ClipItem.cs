using System.IO;
using System.Text.Json.Serialization;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using ToolHub.Core;

namespace ToolHub.Features.ClipHistory;

public enum ClipKind { Text, Image, Files }

/// <summary>Un élément de l'historique du presse-papiers.</summary>
public sealed partial class ClipItem : ObservableObject
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public ClipKind Kind { get; set; }
    /// <summary>Texte brut, ou chemins des fichiers (un par ligne).</summary>
    public string Text { get; set; } = "";
    public string? Html { get; set; }
    public string? Rtf { get; set; }
    /// <summary>Nom du fichier PNG dans le dossier de l'historique.</summary>
    public string? ImageFile { get; set; }
    public int ImageWidth { get; set; }
    public int ImageHeight { get; set; }
    public string Hash { get; set; } = "";
    public string Source { get; set; } = "";
    [ObservableProperty] private DateTime _time = DateTime.Now;
    [ObservableProperty] private bool _pinned;

    partial void OnTimeChanged(DateTime value) => OnPropertyChanged(nameof(TimeLabel));

    [JsonIgnore] public bool HasFormatting => Kind == ClipKind.Text && (Html is not null || Rtf is not null);

    [JsonIgnore]
    public string Preview => Kind switch
    {
        ClipKind.Image => $"Image {ImageWidth} × {ImageHeight}",
        ClipKind.Files => FilesPreview(),
        _ => OneLine(Text, 300),
    };

    [JsonIgnore]
    public string Detail
    {
        get
        {
            var parts = new List<string> { TimeLabel };
            if (Kind == ClipKind.Text) parts.Add(Text.Length == 1 ? "1 caractère" : $"{Format.Number(Text.Length)} caractères");
            if (Kind == ClipKind.Files) { int n = Paths.Length; parts.Add(n == 1 ? "1 fichier" : $"{n} fichiers"); }
            if (HasFormatting) parts.Add("mis en forme");
            if (Source.Length > 0) parts.Add(Source);
            return string.Join(" · ", parts);
        }
    }

    [JsonIgnore]
    public string TimeLabel
    {
        get
        {
            var d = DateTime.Now - Time;
            if (d.TotalMinutes < 1) return "à l'instant";
            if (d.TotalHours < 1) return $"il y a {(int)d.TotalMinutes} min";
            if (Time.Date == DateTime.Today) return "aujourd'hui à " + Time.ToString("HH:mm");
            if (Time.Date == DateTime.Today.AddDays(-1)) return "hier à " + Time.ToString("HH:mm");
            return Time.ToString("dd/MM à HH:mm");
        }
    }

    [JsonIgnore] public string[] Paths => Kind == ClipKind.Files ? Text.Split('\n', StringSplitOptions.RemoveEmptyEntries) : [];

    [JsonIgnore] public string ImagePath => ImageFile is null ? "" : Path.Combine(ClipHistoryService.Folder, ImageFile);

    private BitmapImage? _thumb;

    [JsonIgnore]
    public BitmapImage? Thumbnail
    {
        get
        {
            if (Kind != ClipKind.Image || _thumb is not null) return _thumb;
            try
            {
                var bi = new BitmapImage();
                bi.BeginInit();
                bi.CacheOption = BitmapCacheOption.OnLoad;
                bi.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                bi.UriSource = new Uri(ImagePath);
                if (ImageWidth > 360) bi.DecodePixelWidth = 360;
                bi.EndInit();
                bi.Freeze();
                _thumb = bi;
            }
            catch { }
            return _thumb;
        }
    }

    /// <summary>Rafraîchit les libellés relatifs (« il y a 3 min »).</summary>
    public void Touch() { OnPropertyChanged(nameof(TimeLabel)); OnPropertyChanged(nameof(Detail)); }

    private string FilesPreview()
    {
        var p = Paths;
        if (p.Length == 0) return "";
        var first = Path.GetFileName(p[0].TrimEnd('\\'));
        if (first.Length == 0) first = p[0];
        return p.Length == 1 ? first : $"{first} et {p.Length - 1} autre(s)";
    }

    public static string OneLine(string s, int max)
    {
        var t = s.Trim();
        if (t.Length > max * 2) t = t[..(max * 2)];
        t = System.Text.RegularExpressions.Regex.Replace(t, @"\s+", " ");
        return t.Length > max ? t[..max] + "…" : t;
    }

    public bool Matches(string query)
    {
        if (string.IsNullOrWhiteSpace(query)) return true;
        var q = query.Trim();
        return Text.Contains(q, StringComparison.CurrentCultureIgnoreCase)
            || Source.Contains(q, StringComparison.CurrentCultureIgnoreCase)
            || (Kind == ClipKind.Image && "image".Contains(q, StringComparison.CurrentCultureIgnoreCase));
    }
}

public sealed class ClipLibrary { public List<ClipItem> Items { get; set; } = []; }
