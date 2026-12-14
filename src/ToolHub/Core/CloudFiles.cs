using System.Collections.Concurrent;

namespace ToolHub.Core;

/// <summary>
/// Repère les lecteurs et fichiers cloud (Google Drive en streaming, OneDrive « à la demande »…) :
/// lire leur contenu déclencherait leur téléchargement.
/// </summary>
public static class CloudFiles
{
    private static readonly string[] CloudNames = ["Google Drive", "GoogleDrive", "OneDrive", "Dropbox", "pCloud", "iCloud", "MEGA", "Proton Drive", "kDrive"];

    /// <summary>FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS | FILE_ATTRIBUTE_RECALL_ON_OPEN.</summary>
    public const FileAttributes Placeholder = (FileAttributes)0x00400000 | (FileAttributes)0x00040000;

    private static readonly ConcurrentDictionary<string, bool> DriveCache = new(StringComparer.OrdinalIgnoreCase);

    public static bool IsCloudDrive(DriveInfo d)
    {
        try
        {
            string label = d.VolumeLabel ?? "", fmt = d.DriveFormat ?? "";
            return CloudNames.Any(n => label.Equals(n, StringComparison.OrdinalIgnoreCase) || label.Contains(n + " ", StringComparison.OrdinalIgnoreCase) || label.StartsWith(n, StringComparison.OrdinalIgnoreCase))
                || fmt.Contains("Drive", StringComparison.OrdinalIgnoreCase) || fmt.Contains("Cloud", StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    /// <summary>Vrai si le fichier est sur un lecteur cloud, ou si c'est un fichier cloud non téléchargé.</summary>
    public static bool IsCloudPath(string path)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(path));
            if (string.IsNullOrEmpty(root) || root.StartsWith(@"\\")) return false;
            if (DriveCache.GetOrAdd(root, r => IsCloudDrive(new DriveInfo(r)))) return true;
            return File.Exists(path) && (File.GetAttributes(path) & (Placeholder | FileAttributes.Offline)) != 0;
        }
        catch { return false; }
    }
}
