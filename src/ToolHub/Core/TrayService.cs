using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Wpf.Ui.Controls;
using WinForms = System.Windows.Forms;
using MenuItem = System.Windows.Controls.MenuItem;

namespace ToolHub.Core;

/// <summary>Icône de la zone de notification, son menu et les notifications.</summary>
public sealed class TrayService : IDisposable
{
    private readonly WinForms.NotifyIcon _icon;
    private readonly ContextMenu _menu = new();
    private readonly System.Drawing.Icon _baseIcon;
    private System.Drawing.Icon? _badgeIcon;
    private System.Drawing.Color? _badge;
    private Action? _balloonAction;

    public event EventHandler? OpenRequested;

    /// <summary>Point rouge : enregistrement vidéo en cours.</summary>
    public static readonly System.Drawing.Color RecordingBadge = System.Drawing.Color.FromArgb(0xE8, 0x11, 0x23);
    /// <summary>Point orange : auto-clicker ou macro en marche.</summary>
    public static readonly System.Drawing.Color AutomationBadge = System.Drawing.Color.FromArgb(0xF7, 0x8C, 0x0C);

    public TrayService()
    {
        using var s = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/toolhub.ico"))!.Stream;
        _baseIcon = new System.Drawing.Icon(s, WinForms.SystemInformation.SmallIconSize);
        _icon = new WinForms.NotifyIcon
        {
            Icon = _baseIcon,
            Text = "ToolHub",
            Visible = true,
        };
        _icon.MouseClick += (_, e) =>
        {
            if (e.Button == WinForms.MouseButtons.Right) ShowMenu();
        };
        _icon.MouseDoubleClick += (_, e) =>
        {
            if (e.Button == WinForms.MouseButtons.Left) OpenRequested?.Invoke(this, EventArgs.Empty);
        };
        _icon.BalloonTipClicked += (_, _) => { var a = _balloonAction; _balloonAction = null; a?.Invoke(); };
        _icon.BalloonTipClosed += (_, _) => _balloonAction = null;
        _menu.Opened += (_, _) =>
        {
            // Sans ça, le menu ne se ferme pas quand on clique ailleurs.
            if (PresentationSource.FromVisual(_menu) is HwndSource src) Native.SetForegroundWindow(src.Handle);
        };
    }

    public MenuItem AddItem(string header, SymbolRegular icon, Action action, string? gesture = null)
    {
        var item = new MenuItem { Header = header, Icon = new SymbolIcon(icon), InputGestureText = gesture ?? "" };
        item.Click += (_, _) => action();
        _menu.Items.Add(item);
        return item;
    }

    public MenuItem AddCheckItem(string header, SymbolRegular icon, Action action)
    {
        var item = new MenuItem { Header = header, Icon = new SymbolIcon(icon), IsCheckable = true };
        item.Click += (_, _) => action();
        _menu.Items.Add(item);
        return item;
    }

    public void AddSeparator() => _menu.Items.Add(new Separator());

    private void ShowMenu()
    {
        _menu.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
        _menu.IsOpen = true;
    }

    public void SetTooltip(string text) => _icon.Text = text.Length > 63 ? text[..62] + "…" : text;

    /// <summary>Ajoute un point de couleur sur l'icône (null : icône normale).</summary>
    public void SetBadge(System.Drawing.Color? color)
    {
        if (color == _badge) return;
        _badge = color;
        var old = _badgeIcon;
        _badgeIcon = color is { } c ? MakeBadgeIcon(_baseIcon, c) : null;
        _icon.Icon = _badgeIcon ?? _baseIcon;
        if (old is not null) { Native.DestroyIcon(old.Handle); old.Dispose(); }
    }

    public System.Drawing.Color? Badge => _badge;

    /// <summary>Icône de base avec une pastille dans le coin inférieur droit, cerclée de blanc pour rester visible sur une barre sombre ou claire.</summary>
    internal static System.Drawing.Icon MakeBadgeIcon(System.Drawing.Icon baseIcon, System.Drawing.Color color)
    {
        int w = baseIcon.Width, h = baseIcon.Height;
        using var bmp = new System.Drawing.Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = System.Drawing.Graphics.FromImage(bmp))
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.DrawIcon(baseIcon, new System.Drawing.Rectangle(0, 0, w, h));
            float d = w * 0.56f;
            var outer = new System.Drawing.RectangleF(w - d, h - d, d - 0.5f, d - 0.5f);
            float ring = Math.Max(1.2f, w * 0.08f);
            var inner = System.Drawing.RectangleF.Inflate(outer, -ring, -ring);
            using var white = new System.Drawing.SolidBrush(System.Drawing.Color.White);
            using var fill = new System.Drawing.SolidBrush(color);
            g.FillEllipse(white, outer);
            g.FillEllipse(fill, inner);
        }
        return System.Drawing.Icon.FromHandle(bmp.GetHicon());
    }

    /// <summary>Notification Windows. Le clic dessus exécute <paramref name="onClick"/>.</summary>
    /// <param name="force">Affichée même si les notifications sont désactivées (rappels demandés par l'utilisateur).</param>
    public void Notify(string title, string message, Action? onClick = null, bool warning = false, bool force = false)
    {
        if (!App.Settings.General.ShowNotifications && !warning && !force) return;
        _balloonAction = onClick;
        _icon.ShowBalloonTip(4000, title, string.IsNullOrWhiteSpace(message) ? " " : message,
            warning ? WinForms.ToolTipIcon.Warning : WinForms.ToolTipIcon.None);
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
        if (_badgeIcon is not null) { Native.DestroyIcon(_badgeIcon.Handle); _badgeIcon.Dispose(); }
    }
}
