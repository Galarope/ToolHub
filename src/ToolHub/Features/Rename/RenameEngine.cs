using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using ToolHub.Core;
using Windows.Storage;

namespace ToolHub.Features.Rename;

public sealed partial class RenameItem : ObservableObject
{
    public RenameItem(string path, int order)
    {
        var fi = new FileInfo(path);
        Path = fi.FullName;
        OriginalName = fi.Name;
        Modified = fi.LastWriteTime;
        Size = fi.Length;
        Order = order;
    }

    /// <summary>Emplacement actuel (mis à jour après un renommage ou une annulation).</summary>
    public string Path { get; set; }
    [ObservableProperty] private string _originalName = "";
    public DateTime Modified { get; }
    public long Size { get; }
    public int Order { get; }

    /// <summary>Date de prise de vue (photo) ou d'enregistrement (vidéo), si le fichier en a une.</summary>
    public DateTime? Taken { get; set; }
    public bool TakenLoaded { get; set; }
    public DateTime DateUsed => Taken ?? Modified;

    [ObservableProperty] private string _newName = "";
    [ObservableProperty] private string _note = "";
    [ObservableProperty] private bool _isError;
    [ObservableProperty] private bool _changed;
}

public sealed record RenameMove(RenameItem Item, string From, string To);

/// <summary>Calcul des nouveaux noms (aperçu) et renommage sûr, annulable.</summary>
public static class RenameEngine
{
    private static readonly DateTime Sample = new(2026, 12, 14, 15, 30, 5);

    public static readonly string[] DateFormats =
        ["yyyy-MM-dd", "yyyy-MM-dd HH'h'mm", "yyyy-MM-dd_HH-mm-ss", "yyyyMMdd_HHmmss", "dd-MM-yyyy", "yyyy-MM"];

    /// <summary>Exemples affichés dans la liste des formats.</summary>
    public static IEnumerable<string> DateFormatLabels => DateFormats.Select(f => Sample.ToString(f, CultureInfo.InvariantCulture));

    public static readonly (string Token, string Label)[] Tokens =
        [("{nom}", "Nom d'origine"), ("{n}", "Numéro"), ("{date}", "Date"), ("{dossier}", "Dossier")];

    public static bool UsesDate(RenameSettings s) =>
        s.Template.Contains("{date}", StringComparison.OrdinalIgnoreCase) || s.Sort == RenameSort.DatePriseDeVue;

    // ---------- Tri ----------
    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int StrCmpLogicalW(string a, string b);

    /// <summary>Ordre de la numérotation. Les noms sont triés comme dans l'Explorateur (« 2 » avant « 10 »).</summary>
    public static List<RenameItem> Sorted(IEnumerable<RenameItem> items, RenameSort sort) => sort switch
    {
        RenameSort.Nom => items.Order(Comparer<RenameItem>.Create((a, b) => StrCmpLogicalW(a.OriginalName, b.OriginalName))).ToList(),
        RenameSort.DatePriseDeVue => items.OrderBy(i => i.DateUsed).ThenBy(i => i.Order).ToList(),
        RenameSort.DateModification => items.OrderBy(i => i.Modified).ThenBy(i => i.Order).ToList(),
        RenameSort.Taille => items.OrderBy(i => i.Size).ThenBy(i => i.Order).ToList(),
        _ => items.OrderBy(i => i.Order).ToList(),
    };

    // ---------- Aperçu ----------
    public static void Compute(IReadOnlyList<RenameItem> items, RenameSettings s)
    {
        Regex? rx = null;
        string? regexError = null;
        if (s.UseRegex && s.Search.Length > 0)
        {
            try { rx = new Regex(s.Search, s.MatchCase ? RegexOptions.None : RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(200)); }
            catch (ArgumentException ex) { regexError = "Expression régulière invalide : " + ex.Message; }
        }
        int start = s.NumberStart, step = s.NumberStep == 0 ? 1 : s.NumberStep;
        long last = start + (long)step * Math.Max(0, items.Count - 1);
        int digits = s.NumberDigits > 0 ? s.NumberDigits : Math.Max(Math.Abs((long)start).ToString().Length, Math.Abs(last).ToString().Length);
        string dateFormat = DateFormats[Math.Clamp(s.DateFormat, 0, DateFormats.Length - 1)];
        var fr = CultureInfo.GetCultureInfo("fr-FR");

        // Les fichiers du lot libèrent leur nom actuel : seuls les autres fichiers du dossier bloquent un nom.
        var batch = new HashSet<string>(items.Select(i => i.Path), StringComparer.OrdinalIgnoreCase);
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < items.Count; i++)
        {
            var it = items[i];
            string? error = regexError, note = null;
            string ext = Path.GetExtension(it.OriginalName);
            string stem = Path.GetFileNameWithoutExtension(it.OriginalName);

            if (error is null && s.Search.Length > 0)
            {
                try
                {
                    stem = rx is not null ? rx.Replace(stem, s.Replace)
                        : stem.Replace(s.Search, s.Replace, s.MatchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);
                }
                catch (RegexMatchTimeoutException) { error = "Expression régulière trop lente"; }
            }

            long number = start + (long)step * i;
            string num = (number < 0 ? "-" : "") + Math.Abs(number).ToString().PadLeft(digits, '0');
            string folder = Path.GetFileName(Path.GetDirectoryName(it.Path)) ?? "";
            string name = Regex.Replace(s.Template.Length == 0 ? "{nom}" : s.Template, @"\{(nom|n|date|dossier)\}", m => m.Groups[1].Value.ToLowerInvariant() switch
            {
                "nom" => stem,
                "n" => num,
                "date" => it.DateUsed.ToString(dateFormat, CultureInfo.InvariantCulture),
                _ => folder,
            }, RegexOptions.IgnoreCase);

            name = s.Case switch
            {
                NameCase.Minuscules => name.ToLower(fr),
                NameCase.Majuscules => name.ToUpper(fr),
                NameCase.Titre => fr.TextInfo.ToTitleCase(name.ToLower(fr)),
                _ => name,
            };
            if (s.LowerExtension) ext = ext.ToLowerInvariant();
            name = Sanitize(name);
            if (error is null && name.Length == 0) error = "Nom vide";

            string dir = Path.GetDirectoryName(it.Path)!;
            string candidate = name + ext;
            if (error is null)
            {
                // Nom déjà pris (par un autre fichier du lot ou du dossier) : « nom (2) ».
                for (int k = 2; taken.Contains(Path.Combine(dir, candidate)) || OccupiedOnDisk(dir, candidate, batch); k++)
                {
                    candidate = $"{name} ({k}){ext}";
                    note = "numéro ajouté : nom déjà pris";
                }
                if (Path.Combine(dir, candidate).Length >= 260 || candidate.Length > 255) error = "Nom trop long";
            }
            taken.Add(Path.Combine(dir, error is null ? candidate : it.OriginalName));

            it.NewName = error is null ? candidate : it.OriginalName;
            it.IsError = error is not null;
            it.Changed = error is null && !string.Equals(candidate, it.OriginalName, StringComparison.Ordinal);
            it.Note = error ?? note ?? (it.Changed ? "" : "inchangé");
        }
    }

    private static bool OccupiedOnDisk(string dir, string name, HashSet<string> batch)
    {
        var p = Path.Combine(dir, name);
        return !batch.Contains(p) && (File.Exists(p) || Directory.Exists(p));
    }

    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    /// <summary>Retire les caractères interdits par Windows (\ / : * ? " &lt; &gt; |) et les espaces ou points finaux.</summary>
    public static string Sanitize(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var clean = new string(name.Where(c => !invalid.Contains(c)).ToArray()).Trim().TrimEnd('.', ' ');
        return Reserved.Contains(clean) ? clean + "_" : clean;
    }

    // ---------- Dates de prise de vue ----------
    /// <summary>
    /// Lit la date de prise de vue des photos (EXIF) et d'enregistrement des vidéos, via les propriétés de Windows.
    /// Les fichiers des lecteurs cloud sont ignorés (les lire les téléchargerait) : leur date de modification sert.
    /// </summary>
    public static async Task LoadDatesAsync(IReadOnlyList<RenameItem> items, CancellationToken ct)
    {
        foreach (var it in items)
        {
            ct.ThrowIfCancellationRequested();
            if (it.TakenLoaded) continue;
            it.TakenLoaded = true;
            if (CloudFiles.IsCloudPath(it.Path)) continue;
            try
            {
                var file = await StorageFile.GetFileFromPathAsync(it.Path);
                var props = await file.Properties.RetrievePropertiesAsync(["System.Photo.DateTaken", "System.Media.DateEncoded"]);
                foreach (var key in new[] { "System.Photo.DateTaken", "System.Media.DateEncoded" })
                    if (props.TryGetValue(key, out var v) && v is DateTimeOffset d && d.Year > 1900) { it.Taken = d.LocalDateTime; break; }
            }
            catch { /* pas de propriétés : date de modification */ }
        }
    }

    // ---------- Renommage ----------
    /// <summary>
    /// Renomme en deux temps (vers des noms temporaires, puis vers les noms finaux) : les échanges de noms
    /// (a → b et b → a) fonctionnent. En cas d'erreur, tout est remis comme avant.
    /// </summary>
    public static List<RenameMove> Apply(IEnumerable<RenameItem> items)
    {
        var moves = items.Where(i => i.Changed && !i.IsError)
            .Select(i => new RenameMove(i, i.Path, Path.Combine(Path.GetDirectoryName(i.Path)!, i.NewName))).ToList();
        Execute(moves);
        return moves;
    }

    /// <summary>Annule un renommage : chaque fichier reprend son ancien nom.</summary>
    public static void Undo(List<RenameMove> moves) => Execute(moves.Select(m => m with { From = m.To, To = m.From }).ToList());

    private static void Execute(List<RenameMove> moves)
    {
        var temps = new List<(RenameMove Move, string Temp)>();
        var done = new List<(RenameMove Move, string Temp)>();
        try
        {
            foreach (var m in moves)
            {
                var tmp = Path.Combine(Path.GetDirectoryName(m.From)!, $"~toolhub-{Guid.NewGuid():N}{Path.GetExtension(m.From)}");
                File.Move(m.From, tmp);
                temps.Add((m, tmp));
            }
            foreach (var t in temps)
            {
                if (File.Exists(t.Move.To) || Directory.Exists(t.Move.To))
                    throw new IOException($"« {Path.GetFileName(t.Move.To)} » existe déjà.");
                File.Move(t.Temp, t.Move.To);
                done.Add(t);
            }
        }
        catch (Exception ex)
        {
            // Retour arrière : les fichiers déjà renommés puis ceux restés en nom temporaire.
            foreach (var d in done) try { File.Move(d.Move.To, d.Temp); } catch { }
            foreach (var t in temps) try { File.Move(t.Temp, t.Move.From); } catch (Exception rex) { Log.Error("Retour arrière du renommage : " + t.Temp, rex); }
            throw new IOException("Renommage interrompu, rien n'a été modifié : " + ex.Message, ex);
        }
        foreach (var m in moves)
        {
            m.Item.Path = m.To;
            m.Item.OriginalName = Path.GetFileName(m.To);
        }
    }
}
