using Microsoft.Win32;

namespace ToolHub.Core;

/// <summary>
/// Sous-menu « ToolHub » du clic droit de l'Explorateur (clés de registre de l'utilisateur, sans extension shell).
/// Chaque entrée lance « ToolHub.exe --action &lt;nom&gt; "fichier" » ; ShellBridge transmet à l'instance en cours.
/// Sous Windows 11, les entrées classiques apparaissent dans « Afficher d'autres options » (ou Maj + clic droit).
/// </summary>
public static class ExplorerMenu
{
    private sealed record Entry(string Key, string Label, string Action, string? AppliesTo, string? Icon);

    private const string Pictures = "System.Kind:=picture";
    private const string Pdf = "System.FileExtension:=.pdf";
    private const string Videos = "System.Kind:=video";

    private static readonly Entry[] FileEntries =
    [
        new("01convert", "Convertir…", "convert", $"{Pictures} OR {Pdf}", null),
        new("02optimize", "Optimiser les images…", "optimize", Pictures, null),
        new("03ocr", "Copier le texte de l'image (OCR)", "ocr", Pictures, null),
        new("04pdfmerge", "Fusionner les PDF…", "pdfmerge", Pdf, null),
        new("05pdfpages", "Organiser les pages du PDF…", "pdfpages", Pdf, null),
        new("06pdfcompress", "Compresser le PDF", "pdfcompress", Pdf, null),
        new("07video", "Couper / compresser la vidéo…", "video", Videos, null),
        new("08rename", "Renommer en lot…", "rename", null, null),
    ];

    private static readonly Entry[] FolderEntries =
    [
        new("01rename", "Renommer les fichiers du dossier…", "rename", null, null),
        new("02convert", "Convertir les images du dossier…", "convert", null, null),
        new("03optimize", "Optimiser les images du dossier…", "optimize", null, null),
    ];

    /// <summary>À incrémenter quand les entrées changent : le menu est alors réécrit au démarrage.</summary>
    private const int MenuVersion = 2;

    private const string FilesKey = @"Software\Classes\*\shell\ToolHub";
    private const string FoldersKey = @"Software\Classes\Directory\shell\ToolHub";

    /// <summary>Ajoute (ou met à jour, si l'exe a été déplacé) ou retire le menu selon le réglage.</summary>
    public static void Sync(bool enabled)
    {
        try
        {
            if (enabled) Register(); else Unregister();
        }
        catch (Exception ex) { Log.Error("Menu de l'Explorateur", ex); }
    }

    public static bool IsRegistered()
    {
        using var k = Registry.CurrentUser.OpenSubKey(FilesKey);
        return k is not null;
    }

    public static void Register()
    {
        var exe = AppPaths.ExePath;
        // Déjà à jour (même exe, même version du menu) : rien à réécrire.
        string stamp = $"{MenuVersion}|{exe}";
        using (var files = Registry.CurrentUser.OpenSubKey(FilesKey))
        using (var folders = Registry.CurrentUser.OpenSubKey(FoldersKey))
            if (files?.GetValue("ToolHubStamp") is string s && s.Equals(stamp, StringComparison.OrdinalIgnoreCase) && folders is not null) return;

        Unregister();
        Write(FilesKey, FileEntries, exe);
        Write(FoldersKey, FolderEntries, exe);
        using (var files = Registry.CurrentUser.OpenSubKey(FilesKey, true)) files?.SetValue("ToolHubStamp", stamp);
        Log.Info("Menu clic droit de l'Explorateur ajouté");
    }

    public static void Unregister()
    {
        Registry.CurrentUser.DeleteSubKeyTree(FilesKey, false);
        Registry.CurrentUser.DeleteSubKeyTree(FoldersKey, false);
    }

    private static void Write(string rootPath, Entry[] entries, string exe)
    {
        using var root = Registry.CurrentUser.CreateSubKey(rootPath);
        root.SetValue("MUIVerb", "ToolHub");
        root.SetValue("Icon", $"\"{exe}\",0");
        root.SetValue("SubCommands", "");
        foreach (var e in entries)
        {
            using var k = root.CreateSubKey(@"shell\" + e.Key);
            k.SetValue("MUIVerb", e.Label);
            if (e.Icon is not null) k.SetValue("Icon", e.Icon);
            if (e.AppliesTo is not null) k.SetValue("AppliesTo", e.AppliesTo);
            using var c = k.CreateSubKey("command");
            c.SetValue("", $"\"{exe}\" --action {e.Action} \"%1\"");
        }
    }
}
