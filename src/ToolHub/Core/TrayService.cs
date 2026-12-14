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
    private Action? _balloonAction;

    public event EventHandler? OpenRequested;

    public TrayService()
    {
        using var s = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/toolhub.ico"))!.Stream;
        _icon = new WinForms.NotifyIcon
        {
            Icon = new System.Drawing.Icon(s, WinForms.SystemInformation.SmallIconSize),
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

    public void AddItem(string header, SymbolRegular icon, Action action, string? gesture = null)
    {
        var item = new MenuItem { Header = header, Icon = new SymbolIcon(icon), InputGestureText = gesture ?? "" };
        item.Click += (_, _) => action();
        _menu.Items.Add(item);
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

    public void SetTooltip(string text) => _icon.Text = text.Length > 63 ? text[..63] : text;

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
    }
}
