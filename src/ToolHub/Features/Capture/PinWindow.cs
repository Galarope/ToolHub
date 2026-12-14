using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using ToolHub.Core;
using Wpf.Ui.Controls;
using DRect = System.Drawing.Rectangle;
using Image = System.Windows.Controls.Image;
using MenuItem = System.Windows.Controls.MenuItem;
using TextBlock = System.Windows.Controls.TextBlock;

namespace ToolHub.Features.Capture;

/// <summary>
/// Capture épinglée à l'écran : l'image reste par-dessus les autres fenêtres, à l'endroit où elle a été prise.
/// Glisser pour déplacer, molette pour zoomer, Ctrl+molette pour la transparence, double-clic ou Échap pour fermer.
/// </summary>
public sealed class PinWindow : Window
{
    /// <summary>Place laissée autour de l'image pour l'ombre (DIP).</summary>
    private const double Pad = 10;
    private const double MinZoom = 0.1, MaxZoom = 8;
    private static readonly List<PinWindow> Pins = [];

    private readonly BitmapSource _image;
    private string? _path;
    private readonly Image _view;
    private readonly Border _badge;
    private readonly TextBlock _badgeText = new() { Foreground = Brushes.White, FontSize = 12 };
    private readonly DispatcherTimer _badgeTimer = new() { Interval = TimeSpan.FromMilliseconds(1100) };
    /// <summary>Pixels physiques par DIP sur l'écran où l'épingle apparaît : l'image s'affiche à sa taille réelle.</summary>
    private readonly double _scale;
    private double _zoom;
    /// <summary>Emplacement voulu pour l'image (pixels physiques), tant que la fenêtre n'a pas été placée.</summary>
    private DRect? _placement;

    public static int Count => Pins.Count;

    /// <summary>Épingle une image. Sans zone, elle apparaît au centre de l'écran de la souris.</summary>
    public static PinWindow Pin(BitmapSource image, DRect? area = null, string? path = null)
    {
        var w = new PinWindow(image, area, path);
        w.Show();
        w.Activate();
        App.Stats.Add(StatKeys.Pins);
        return w;
    }

    public static void CloseAll()
    {
        foreach (var p in Pins.ToList()) p.Close();
    }

    private PinWindow(BitmapSource image, DRect? area, string? path)
    {
        _image = image;
        _path = path;
        Title = "Capture épinglée — ToolHub";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        ShowInTaskbar = false;
        Topmost = true;
        WindowStartupLocation = WindowStartupLocation.Manual;
        UseLayoutRounding = true;

        // Emplacement : sur la zone capturée, sinon au centre de l'écran de la souris (réduite si elle est trop grande).
        int pw = image.PixelWidth, ph = image.PixelHeight;
        if (area is { } a && a.Width > 0 && a.Height > 0)
        {
            _scale = Native.MonitorWorkAt(a.Left + a.Width / 2, a.Top + a.Height / 2).scale;
            _zoom = 1;
            _placement = new DRect(a.Left, a.Top, pw, ph);
        }
        else
        {
            Native.GetCursorPos(out var pt);
            var (work, scale) = Native.MonitorWorkAt(pt.X, pt.Y);
            _scale = scale;
            _zoom = Math.Min(1, Math.Min(work.Width * 0.8 / pw, work.Height * 0.8 / ph));
            int w = (int)(pw * _zoom), h = (int)(ph * _zoom);
            _placement = new DRect(work.Left + (work.Width - w) / 2, work.Top + (work.Height - h) / 2, w, h);
        }

        _view = new Image { Source = image, Stretch = Stretch.Fill };
        RenderOptions.SetBitmapScalingMode(_view, BitmapScalingMode.HighQuality);

        _badge = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xC0, 0, 0, 0)), CornerRadius = new CornerRadius(4), Padding = new Thickness(6, 2, 6, 2),
            Margin = new Thickness(6), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            Child = _badgeText, Visibility = Visibility.Collapsed, IsHitTestVisible = false,
        };
        _badgeTimer.Tick += (_, _) => { _badgeTimer.Stop(); _badge.Visibility = Visibility.Collapsed; };

        var inner = new Grid();
        inner.Children.Add(_view);
        inner.Children.Add(_badge);
        var frame = new Border
        {
            Margin = new Thickness(Pad), BorderThickness = new Thickness(1), Child = inner, Cursor = Cursors.SizeAll,
            BorderBrush = new SolidColorBrush(Color.FromArgb(0xD0, 0x3D, 0x8B, 0xFF)),
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 12, ShadowDepth = 2, Opacity = 0.45 },
            ToolTip = "Glisser : déplacer  •  Molette : zoom  •  Ctrl+molette : transparence\nDouble-clic ou Échap : fermer  •  Clic droit : options",
        };
        ToolTipService.SetInitialShowDelay(frame, 1500);
        Content = frame;
        ApplyZoom(showBadge: false);

        frame.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount == 2) { Close(); return; }
            _placement = null;
            try { DragMove(); } catch (InvalidOperationException) { }
        };
        MouseWheel += OnWheel;
        KeyDown += OnKey;
        frame.ContextMenuOpening += (_, _) => frame.ContextMenu = BuildMenu();
        frame.ContextMenu = BuildMenu();

        // Placement en pixels physiques, avant l'affichage puis une fois la fenêtre à l'échelle de son écran.
        SourceInitialized += (_, _) => ApplyPlacement();
        ContentRendered += (_, _) => { ApplyPlacement(); _placement = null; };
        Pins.Add(this);
        Closed += (_, _) => Pins.Remove(this);
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        if (_placement is not null) Dispatcher.BeginInvoke(ApplyPlacement, DispatcherPriority.Loaded);
    }

    private void ApplyPlacement()
    {
        if (_placement is not { } p) return;
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        int pad = (int)Math.Round(Pad * _scale) + 1; // +1 : la bordure
        Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, p.Left - pad, p.Top - pad, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
    }

    private void ApplyZoom(bool showBadge = true)
    {
        _view.Width = _image.PixelWidth / _scale * _zoom;
        _view.Height = _image.PixelHeight / _scale * _zoom;
        // Taille réelle : pixels nets ; agrandi : pixels visibles plutôt que flous.
        RenderOptions.SetBitmapScalingMode(_view, _zoom > 1.01 ? BitmapScalingMode.NearestNeighbor : BitmapScalingMode.HighQuality);
        if (showBadge) ShowBadge($"{Math.Round(_zoom * 100)} %");
    }

    private void ShowBadge(string text)
    {
        _badgeText.Text = text;
        _badge.Visibility = Visibility.Visible;
        _badgeTimer.Stop();
        _badgeTimer.Start();
    }

    private void SetZoom(double zoom)
    {
        _zoom = Math.Clamp(zoom, MinZoom, MaxZoom);
        ApplyZoom();
    }

    private void SetOpacity(double value)
    {
        Opacity = Math.Clamp(Math.Round(value, 1), 0.2, 1);
        ShowBadge($"Opacité {Math.Round(Opacity * 100)} %");
    }

    private void OnWheel(object sender, MouseWheelEventArgs e)
    {
        bool up = e.Delta > 0;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) SetOpacity(Opacity + (up ? 0.1 : -0.1));
        else SetZoom(up ? _zoom * 1.1 : _zoom / 1.1);
        e.Handled = true;
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        bool ctrl = Keyboard.Modifiers == ModifierKeys.Control;
        switch (e.Key)
        {
            case Key.Escape: Close(); break;
            case Key.C when ctrl: Copy(); break;
            case Key.S when ctrl: SaveAs(); break;
            case Key.E when ctrl: Annotate(); break;
            case Key.D0 or Key.NumPad0: SetZoom(1); break;
            case Key.Add or Key.OemPlus: SetZoom(_zoom * 1.1); break;
            case Key.Subtract or Key.OemMinus: SetZoom(_zoom / 1.1); break;
            default: return;
        }
        e.Handled = true;
    }

    private ContextMenu BuildMenu()
    {
        var menu = new ContextMenu();
        MenuItem Item(string header, SymbolRegular icon, Action action, string gesture = "")
        {
            var mi = new MenuItem { Header = header, Icon = new SymbolIcon(icon), InputGestureText = gesture };
            mi.Click += (_, _) => action();
            menu.Items.Add(mi);
            return mi;
        }

        Item("Copier", SymbolRegular.Copy24, Copy, "Ctrl+C");
        Item("Enregistrer sous…", SymbolRegular.Save24, SaveAs, "Ctrl+S");
        Item("Annoter dans l'éditeur", SymbolRegular.ImageEdit24, Annotate, "Ctrl+E");
        menu.Items.Add(new Separator());
        Item($"Taille réelle (100 %)", SymbolRegular.ZoomIn24, () => SetZoom(1), "0");

        var opacity = new MenuItem { Header = "Opacité", Icon = new SymbolIcon(SymbolRegular.Eye24) };
        foreach (var pct in new[] { 100, 80, 60, 40 })
        {
            var v = pct / 100.0;
            var mi = new MenuItem { Header = $"{pct} %", IsCheckable = true, IsChecked = Math.Abs(Opacity - v) < 0.05 };
            mi.Click += (_, _) => SetOpacity(v);
            opacity.Items.Add(mi);
        }
        menu.Items.Add(opacity);
        menu.Items.Add(new Separator());
        Item("Fermer", SymbolRegular.Dismiss24, Close, "Échap");
        if (Pins.Count > 1) Item($"Fermer toutes les épingles ({Pins.Count})", SymbolRegular.DismissCircle24, CloseAll);
        return menu;
    }

    private void Copy()
    {
        try { ImageUtil.CopyToClipboard(_image); ShowBadge("Copiée"); }
        catch (Exception ex) { Log.Error("Copie de l'épingle", ex); }
    }

    private void SaveAs()
    {
        var s = App.Settings.Capture;
        var dlg = new SaveFileDialog
        {
            Filter = "Image PNG|*.png|Image JPG|*.jpg",
            FileName = _path is null ? $"{(string.IsNullOrWhiteSpace(s.FilePrefix) ? "Capture" : s.FilePrefix.Trim())}_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}.png" : Path.GetFileName(_path),
            InitialDirectory = _path is null ? s.Folder : Path.GetDirectoryName(_path),
        };
        try { if (!string.IsNullOrEmpty(dlg.InitialDirectory)) Directory.CreateDirectory(dlg.InitialDirectory); } catch { }
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            ImageUtil.Save(_image, dlg.FileName, s.JpgQuality);
            _path = dlg.FileName;
            ShowBadge("Enregistrée");
        }
        catch (Exception ex)
        {
            Log.Error("Enregistrement de l'épingle", ex);
            System.Windows.MessageBox.Show(this, "Enregistrement impossible : " + ex.Message, "ToolHub", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void Annotate()
    {
        var editor = _path is not null && File.Exists(_path) ? new ImageEditorWindow(_path) : new ImageEditorWindow(_image);
        editor.Show();
        editor.Activate();
    }
}
