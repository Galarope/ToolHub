using System.Text;
using System.Windows;
using System.Windows.Interop;

namespace ToolHub.Core;

/// <summary>
/// Glisser-déposer de fichiers depuis l'Explorateur vers une fenêtre administrateur.
/// Windows bloque le glisser-déposer OLE vers une appli élevée ; l'ancien message WM_DROPFILES,
/// autorisé explicitement, continue de fonctionner.
/// </summary>
public static class FileDrop
{
    public static void Enable(Window window, Action<string[]>? handler = null)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;
        Native.ChangeWindowMessageFilterEx(hwnd, Native.WM_DROPFILES, Native.MSGFLT_ALLOW, IntPtr.Zero);
        Native.ChangeWindowMessageFilterEx(hwnd, Native.WM_COPYDATA, Native.MSGFLT_ALLOW, IntPtr.Zero);
        Native.ChangeWindowMessageFilterEx(hwnd, Native.WM_COPYGLOBALDATA, Native.MSGFLT_ALLOW, IntPtr.Zero);
        Native.DragAcceptFiles(hwnd, true);
        HwndSource.FromHwnd(hwnd)?.AddHook((IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled) =>
        {
            if (msg != Native.WM_DROPFILES) return IntPtr.Zero;
            handled = true;
            var files = Read(w);
            if (handler is not null) handler(files);
            else if (window is MainWindow mw && mw.CurrentPage is IFileDropTarget target) target.OnFilesDropped(files);
            return IntPtr.Zero;
        });
    }

    private static string[] Read(IntPtr hDrop)
    {
        try
        {
            uint count = Native.DragQueryFile(hDrop, 0xFFFFFFFF, null, 0);
            var result = new string[count];
            for (uint i = 0; i < count; i++)
            {
                uint len = Native.DragQueryFile(hDrop, i, null, 0);
                var sb = new StringBuilder((int)len + 1);
                Native.DragQueryFile(hDrop, i, sb, len + 1);
                result[i] = sb.ToString();
            }
            return result;
        }
        finally { Native.DragFinish(hDrop); }
    }
}
