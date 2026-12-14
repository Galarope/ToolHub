using System.Collections.ObjectModel;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Windows.Media.Imaging;
using ToolHub.Core;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace ToolHub.Features.Ocr;

public sealed record OcrEntry(DateTime Time, string Text)
{
    public string Preview => Text.Length > 220 ? Text[..220].Replace('\n', ' ') + "…" : Text.Replace('\n', ' ');
    public string TimeLabel => Time.ToString("dd/MM HH:mm");
}

/// <summary>Reconnaissance de texte avec le moteur OCR intégré à Windows (hors ligne).</summary>
public sealed class OcrService(OcrSettings settings)
{
    public ObservableCollection<OcrEntry> History { get; } = [];

    public static IReadOnlyList<Language> AvailableLanguages => OcrEngine.AvailableRecognizerLanguages;

    private OcrEngine? CreateEngine()
    {
        if (!string.IsNullOrEmpty(settings.Language))
        {
            try
            {
                var lang = new Language(settings.Language);
                if (OcrEngine.IsLanguageSupported(lang)) return OcrEngine.TryCreateFromLanguage(lang);
            }
            catch { }
        }
        return OcrEngine.TryCreateFromUserProfileLanguages();
    }

    public async Task CaptureAndRecognizeAsync()
    {
        var sel = SelectionOverlay.Pick(PickMode.Region,
            "Sélectionnez le texte à copier  •  Clic : fenêtre survolée  •  Échap : annuler");
        if (sel?.Image is not { } img) return;
        try
        {
            var text = await RecognizeAsync(img);
            if (string.IsNullOrWhiteSpace(text))
            {
                App.Tray.Notify("Aucun texte détecté", "Essayez une zone plus grande ou plus nette.");
                return;
            }
            ImageUtil.CopyText(text);
            Add(text);
            App.Tray.Notify("Texte copié", text.Length > 120 ? text[..120] + "…" : text);
        }
        catch (Exception ex)
        {
            Log.Error("OCR", ex);
            App.Tray.Notify("OCR impossible", ex.Message, warning: true);
        }
    }

    public void Add(string text)
    {
        History.Insert(0, new OcrEntry(DateTime.Now, text));
        while (History.Count > 50) History.RemoveAt(History.Count - 1);
        App.Stats.Add(StatKeys.Ocr);
    }

    public async Task<string> RecognizeAsync(BitmapSource image)
    {
        var engine = CreateEngine() ?? throw new InvalidOperationException(
            "Aucune langue OCR n'est installée. Ajoutez une langue dans Paramètres Windows > Heure et langue > Langue et région.");

        // Le moteur lit mieux les petits textes agrandis.
        double scale = 1;
        int maxSide = Math.Max(image.PixelWidth, image.PixelHeight);
        if (maxSide < 1600) scale = Math.Min(3, 1600.0 / maxSide);
        if (image.PixelHeight < 50) scale = Math.Max(scale, 3);
        if (scale > 1.05) image = ImageUtil.Scale(image, scale);
        if (Math.Max(image.PixelWidth, image.PixelHeight) > OcrEngine.MaxImageDimension)
            image = ImageUtil.Scale(image, (OcrEngine.MaxImageDimension - 1.0) / Math.Max(image.PixelWidth, image.PixelHeight));

        var px = ImageUtil.GetPixels(image, out _);
        using var sb = SoftwareBitmap.CreateCopyFromBuffer(px.AsBuffer(), BitmapPixelFormat.Bgra8, image.PixelWidth, image.PixelHeight, BitmapAlphaMode.Premultiplied);
        var result = await engine.RecognizeAsync(sb);

        var lines = result.Lines.Select(l => JoinWords(l, engine.RecognizerLanguage)).ToList();
        return settings.KeepLineBreaks ? string.Join(Environment.NewLine, lines) : string.Join(" ", lines);
    }

    /// <summary>Les langues sans espaces (chinois, japonais) ne doivent pas recevoir d'espaces entre les mots.</summary>
    private static string JoinWords(OcrLine line, Language lang)
    {
        var tag = lang.LanguageTag;
        bool noSpaces = tag.StartsWith("zh") || tag.StartsWith("ja");
        return noSpaces ? string.Concat(line.Words.Select(w => w.Text)) : line.Text;
    }

    public async Task<string> RecognizeFileAsync(string path) => await RecognizeAsync(ImageUtil.Load(path));
}
