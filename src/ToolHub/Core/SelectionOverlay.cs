using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using DRect = System.Drawing.Rectangle;

namespace ToolHub.Core;

public enum PickMode { Region, Point, Color }

public sealed class SelectionResult
{
    /// <summary>Zone choisie en pixels physiques (coordonnées absolues du bureau virtuel).</summary>
    public DRect Area { get; init; }
    public System.Drawing.Point Point { get; init; }
    public Color Color { get; init; }
    /// <summary>Image figée de la zone choisie (capture prise avant l'ouverture de l'overlay).</summary>
    public BitmapSource? Image { get; init; }
}

/// <summary>
/// Fenêtre plein écran (tous les moniteurs) qui affiche une image figée de l'écran et permet de choisir
/// une zone, une fenêtre, un point ou une couleur. Une loupe facilite la précision au pixel près.
/// </summary>
public sealed class SelectionOverlay : Window
{
    private readonly PickMode _mode;
    private readonly BitmapSource _screen;
    private readonly byte[] _pixels;
    private readonly int _stride;
    private readonly DRect _virtual;
    private readonly List<WindowInfo> _windows;
    private readonly bool _allowWindows;

    private readonly Grid _root = new();
    private readonly System.Windows.Shapes.Path _dim;
    private readonly Rectangle _selRect;
    private readonly Border _sizeLabel;
    private readonly TextBlock _sizeText = new() { Foreground = Brushes.White, FontSize = 12 };
    private readonly Border _loupe;
    private readonly Image _loupeImage = new();
    private readonly TextBlock _loupeText = new() { Foreground = Brushes.White, FontSize = 12, FontFamily = new FontFamily("Consolas") };
    private readonly Border _loupeSwatch = new() { Width = 14, Height = 14, BorderBrush = Brushes.White, BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 6, 0) };
    private readonly Border _hint;

    private bool _dragging;
    private System.Drawing.Point _start, _current;
    private DRect? _hoverWindow;
    private DRect? _selection;

    public SelectionResult? Result { get; private set; }

    private SelectionOverlay(PickMode mode, string hint, bool allowWindows)
    {
        _mode = mode;
        _allowWindows = allowWindows && mode == PickMode.Region;
        _virtual = Native.VirtualScreen;
        _screen = ScreenCapture.Capture(_virtual);
        _pixels = ImageUtil.GetPixels(_screen, out _stride);
        _windows = _allowWindows ? ScreenCapture.VisibleWindows() : [];

        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        Background = Brushes.Black;
        Cursor = Cursors.Cross;
        Title = "Sélection ToolHub";
        Left = -32000; Top = -32000; Width = 10; Height = 10; // positionnée en pixels physiques dans OnSourceInitialized

        var img = new Image { Source = _screen, Stretch = Stretch.Fill };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.NearestNeighbor);
        _root.Children.Add(img);

        _dim = new System.Windows.Shapes.Path { Fill = new SolidColorBrush(Color.FromArgb(mode == PickMode.Color ? (byte)0 : (byte)110, 0, 0, 0)), IsHitTestVisible = false };
        _root.Children.Add(_dim);

        _selRect = new Rectangle
        {
            Stroke = new SolidColorBrush(Color.FromRgb(59, 130, 246)), StrokeThickness = 2,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            Visibility = Visibility.Collapsed, IsHitTestVisible = false,
        };
        _root.Children.Add(_selRect);

        _sizeLabel = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(220, 20, 20, 24)), CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 2, 6, 2), Child = _sizeText, Visibility = Visibility.Collapsed,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false,
        };
        _root.Children.Add(_sizeLabel);

        // Loupe
        RenderOptions.SetBitmapScalingMode(_loupeImage, BitmapScalingMode.NearestNeighbor);
        _loupeImage.Width = 165; _loupeImage.Height = 165;
        var loupeGrid = new Grid();
        loupeGrid.Children.Add(_loupeImage);
        loupeGrid.Children.Add(new Rectangle { Width = 13, Height = 13, Stroke = Brushes.White, StrokeThickness = 1, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
        var info = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(6, 4, 6, 4) };
        info.Children.Add(_loupeSwatch);
        info.Children.Add(_loupeText);
        var loupeStack = new StackPanel();
        loupeStack.Children.Add(new Border { BorderBrush = Brushes.White, BorderThickness = new Thickness(0, 0, 0, 1), Child = loupeGrid });
        loupeStack.Children.Add(info);
        _loupe = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(235, 20, 20, 24)), BorderBrush = new SolidColorBrush(Color.FromArgb(160, 255, 255, 255)),
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Child = loupeStack, ClipToBounds = true,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false,
        };
        _root.Children.Add(_loupe);

        _hint = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(220, 20, 20, 24)), CornerRadius = new CornerRadius(8),
            Padding = new Thickness(14, 8, 14, 8), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 24, 0, 0), IsHitTestVisible = false,
            Child = new TextBlock { Text = hint, Foreground = Brushes.White, FontSize = 13 },
        };
        _root.Children.Add(_hint);

        Content = _root;
        UpdateDim();
    }

    /// <summary>Ouvre l'overlay et attend le choix de l'utilisateur. Retourne null si annulé.</summary>
    public static SelectionResult? Pick(PickMode mode, string? hint = null, bool allowWindows = true)
    {
        hint ??= mode switch
        {
            PickMode.Color => "Cliquez pour prélever la couleur  •  Flèches : déplacer d'un pixel  •  Entrée : valider  •  Échap : annuler",
            PickMode.Point => "Cliquez sur la position voulue  •  Échap : annuler",
            _ => allowWindows
                ? "Glissez pour sélectionner une zone  •  Clic : fenêtre survolée  •  Espace : écran entier  •  Échap : annuler"
                : "Glissez pour sélectionner une zone  •  Espace : écran entier  •  Échap : annuler",
        };
        var w = new SelectionOverlay(mode, hint, allowWindows);
        w.ShowDialog();
        return w.Result;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var src = (HwndSource)PresentationSource.FromVisual(this)!;
        // Empêche WPF de redimensionner la fenêtre quand elle chevauche des écrans de DPI différents.
        src.AddHook((IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled) =>
        {
            if (msg == Native.WM_DPICHANGED) handled = true;
            return IntPtr.Zero;
        });
        Native.SetWindowPos(src.Handle, Native.HWND_TOPMOST, _virtual.Left, _virtual.Top, _virtual.Width, _virtual.Height, Native.SWP_SHOWWINDOW);
    }

    protected override void OnContentRendered(EventArgs e)
    {
        base.OnContentRendered(e);
        var h = new WindowInteropHelper(this).Handle;
        Native.SetForegroundWindow(h);
        Activate();
        Focus();
        Native.GetCursorPos(out var p);
        OnMove(new System.Drawing.Point(p.X, p.Y));
    }

    // ---------- Conversions de coordonnées ----------
    private double ScaleX => _root.ActualWidth / _virtual.Width;
    private double ScaleY => _root.ActualHeight / _virtual.Height;

    private System.Drawing.Point ToPhysical(Point dip) =>
        new((int)Math.Floor(dip.X / ScaleX) + _virtual.Left, (int)Math.Floor(dip.Y / ScaleY) + _virtual.Top);

    private Rect ToDip(DRect r) =>
        new((r.Left - _virtual.Left) * ScaleX, (r.Top - _virtual.Top) * ScaleY, r.Width * ScaleX, r.Height * ScaleY);

    // ---------- Souris / clavier ----------
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        var p = ToPhysical(e.GetPosition(_root));
        if (_mode is PickMode.Color or PickMode.Point) { Finish(p); return; }
        _dragging = true;
        _start = _current = p;
        CaptureMouse();
    }

    protected override void OnMouseMove(MouseEventArgs e) => OnMove(ToPhysical(e.GetPosition(_root)));

    private void OnMove(System.Drawing.Point p)
    {
        _current = p;
        if (_mode == PickMode.Region)
        {
            if (_dragging && (Math.Abs(p.X - _start.X) > 3 || Math.Abs(p.Y - _start.Y) > 3))
            {
                _hoverWindow = null;
                _selection = Normalize(_start, p);
            }
            else if (!_dragging && _allowWindows)
            {
                _hoverWindow = _windows.FirstOrDefault(w => w.Bounds.Contains(p))?.Bounds;
                if (_hoverWindow is { } hw) { hw.Intersect(_virtual); _hoverWindow = hw; }
            }
            UpdateDim();
        }
        UpdateLoupe(p);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (!_dragging) return;
        _dragging = false;
        ReleaseMouseCapture();
        if (_selection is { Width: >= 4, Height: >= 4 } sel) FinishRegion(sel);
        else if (_hoverWindow is { } hw && hw.Width > 0) FinishRegion(hw);
        else { _selection = null; UpdateDim(); }
    }

    protected override void OnMouseRightButtonDown(MouseButtonEventArgs e) => Cancel();

    protected override void OnKeyDown(KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape: Cancel(); break;
            case Key.Space when _mode == PickMode.Region:
                var mon = Native.MonitorBoundsAt(_current.X, _current.Y);
                mon.Intersect(_virtual);
                FinishRegion(mon);
                break;
            case Key.Enter when _mode is PickMode.Color or PickMode.Point:
                Finish(_current);
                break;
            case Key.Left or Key.Right or Key.Up or Key.Down:
                int dx = e.Key == Key.Left ? -1 : e.Key == Key.Right ? 1 : 0;
                int dy = e.Key == Key.Up ? -1 : e.Key == Key.Down ? 1 : 0;
                Native.SetCursorPos(_current.X + dx, _current.Y + dy);
                OnMove(new System.Drawing.Point(_current.X + dx, _current.Y + dy));
                break;
        }
        e.Handled = true;
    }

    private void Cancel() { Result = null; Close(); }

    private void Finish(System.Drawing.Point p)
    {
        Result = new SelectionResult { Point = p, Color = PixelAt(p), Area = new DRect(p.X, p.Y, 1, 1) };
        Close();
    }

    private void FinishRegion(DRect r)
    {
        r.Intersect(_virtual);
        if (r.Width <= 0 || r.Height <= 0) { Cancel(); return; }
        var crop = ImageUtil.Crop(_screen, new Int32Rect(r.Left - _virtual.Left, r.Top - _virtual.Top, r.Width, r.Height));
        Result = new SelectionResult { Area = r, Image = crop, Point = new(r.Left, r.Top) };
        Close();
    }

    private static DRect Normalize(System.Drawing.Point a, System.Drawing.Point b)
    {
        int x = Math.Min(a.X, b.X), y = Math.Min(a.Y, b.Y);
        return new DRect(x, y, Math.Abs(a.X - b.X) + 1, Math.Abs(a.Y - b.Y) + 1);
    }

    private Color PixelAt(System.Drawing.Point p)
    {
        int x = Math.Clamp(p.X - _virtual.Left, 0, _virtual.Width - 1);
        int y = Math.Clamp(p.Y - _virtual.Top, 0, _virtual.Height - 1);
        int i = y * _stride + x * 4;
        return Color.FromRgb(_pixels[i + 2], _pixels[i + 1], _pixels[i]);
    }

    // ---------- Rendu ----------
    private void UpdateDim()
    {
        var full = new RectangleGeometry(new Rect(0, 0, Math.Max(_root.ActualWidth, 1), Math.Max(_root.ActualHeight, 1)));
        var target = _selection ?? _hoverWindow;
        if (target is { } t && _mode == PickMode.Region)
        {
            var r = ToDip(t);
            _dim.Data = new CombinedGeometry(GeometryCombineMode.Exclude, full, new RectangleGeometry(r));
            _selRect.Margin = new Thickness(r.Left - 1, r.Top - 1, 0, 0);
            _selRect.Width = r.Width + 2; _selRect.Height = r.Height + 2;
            _selRect.Visibility = Visibility.Visible;
            _selRect.StrokeDashArray = _selection is null ? [4, 3] : null;
            _sizeText.Text = $"{t.Width} × {t.Height}";
            _sizeLabel.Visibility = Visibility.Visible;
            double ly = r.Top - 26 < 0 ? r.Top + 6 : r.Top - 26;
            _sizeLabel.Margin = new Thickness(r.Left, ly, 0, 0);
        }
        else
        {
            _dim.Data = full;
            _selRect.Visibility = Visibility.Collapsed;
            _sizeLabel.Visibility = Visibility.Collapsed;
        }
    }

    private void UpdateLoupe(System.Drawing.Point p)
    {
        const int n = 15; // pixels affichés
        int cx = p.X - _virtual.Left, cy = p.Y - _virtual.Top;
        int x0 = Math.Clamp(cx - n / 2, 0, Math.Max(0, _screen.PixelWidth - n));
        int y0 = Math.Clamp(cy - n / 2, 0, Math.Max(0, _screen.PixelHeight - n));
        try { _loupeImage.Source = new CroppedBitmap(_screen, new Int32Rect(x0, y0, Math.Min(n, _screen.PixelWidth), Math.Min(n, _screen.PixelHeight))); }
        catch { }
        var c = PixelAt(p);
        _loupeSwatch.Background = new SolidColorBrush(c);
        _loupeText.Text = _mode == PickMode.Color
            ? $"#{c.R:X2}{c.G:X2}{c.B:X2}   {c.R}, {c.G}, {c.B}"
            : $"{p.X}, {p.Y}";

        var dip = new Point((p.X - _virtual.Left) * ScaleX, (p.Y - _virtual.Top) * ScaleY);
        double w = 170, h = 200;
        double lx = dip.X + 24, ly = dip.Y + 24;
        if (lx + w > _root.ActualWidth) lx = dip.X - w - 16;
        if (ly + h > _root.ActualHeight) ly = dip.Y - h - 16;
        _loupe.Margin = new Thickness(Math.Max(0, lx), Math.Max(0, ly), 0, 0);
        _loupe.Visibility = _dragging && _mode == PickMode.Region ? Visibility.Collapsed : Visibility.Visible;

        // La bulle d'aide s'efface quand le curseur passe dessous.
        _hint.Opacity = dip.Y < 90 ? 0.15 : 1;
    }
}
