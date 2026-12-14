using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

namespace ToolHub.Core;

/// <summary>Ouverture de dossiers et de fichiers dans l'Explorateur, miniatures Windows.</summary>
public static class ShellUtil
{
    public static void OpenFolder(string folder)
    {
        try
        {
            Directory.CreateDirectory(folder);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
        }
        catch (Exception ex) { Log.Error("Ouverture du dossier", ex); }
    }

    /// <summary>Ouvre le dossier du fichier avec le fichier sélectionné.</summary>
    public static void ShowInFolder(string file)
    {
        try
        {
            if (File.Exists(file)) Process.Start("explorer.exe", $"/select,\"{file}\"");
            else OpenFolder(Path.GetDirectoryName(file)!);
        }
        catch (Exception ex) { Log.Error("Affichage dans le dossier", ex); }
    }

    /// <summary>Ouvre le fichier avec l'application par défaut (lecteur vidéo, visionneuse…).</summary>
    public static void OpenFile(string file)
    {
        try { Process.Start(new ProcessStartInfo(file) { UseShellExecute = true }); }
        catch (Exception ex) { Log.Error("Ouverture du fichier", ex); }
    }

    // ---------- Miniatures (celles de l'Explorateur, y compris pour les vidéos) ----------
    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig] int GetImage(NativeSize size, int flags, out IntPtr phbm);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeSize { public int Width, Height; }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    private static extern void SHCreateItemFromParsingName(string path, IntPtr pbc, [MarshalAs(UnmanagedType.LPStruct)] Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory ppv);

    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr h);

    public static BitmapSource? Thumbnail(string path, int size)
    {
        IShellItemImageFactory? f = null;
        try
        {
            SHCreateItemFromParsingName(path, IntPtr.Zero, typeof(IShellItemImageFactory).GUID, out f);
            // 0x0 = miniature, ou icône si aucune miniature n'est disponible.
            if (f.GetImage(new NativeSize { Width = size, Height = size }, 0, out var hbm) != 0 || hbm == IntPtr.Zero) return null;
            try
            {
                var bmp = Imaging.CreateBitmapSourceFromHBitmap(hbm, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                bmp.Freeze();
                return bmp;
            }
            finally { DeleteObject(hbm); }
        }
        catch { return null; }
        finally { if (f is not null) Marshal.ReleaseComObject(f); }
    }
}
