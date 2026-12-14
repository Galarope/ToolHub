using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using SixLabors.ImageSharp.Processing;
using ToolHub.Core;
using Wpf.Ui.Controls;
using ISRect = SixLabors.ImageSharp.Rectangle;
using TextBox = System.Windows.Controls.TextBox;

namespace ToolHub.Features.Capture;

/// <summary>
/// Mini-éditeur : annotations (flèche, formes, texte, numéros), flou/pixelisation, rognage, transformations et
/// réglages de couleur. Chaque opération est appliquée directement à l'image (annulation sur 30 niveaux).
/// </summary>
public partial class ImageEditorWindow : FluentWindow
{
    private enum Tool { Arrow, Rect, Ellipse, Pen, Highlight, Text, Number, Blur, Pixelate, Crop }

    private static readonly Color[] Palette =
    [
        Color.FromRgb(239, 68, 68), Color.FromRgb(249, 115, 22), Color.FromRgb(250, 204, 21), Color.FromRgb(34, 197, 94),
        Color.FromRgb(59, 130, 246), Color.FromRgb(168, 85, 247), Colors.White, Colors.Black,
    ];

    /// <summary>Réglages de couleur non destructifs (de -100 à +100), appliqués par-dessus l'image.</summary>
    private readonly record struct Adj(double B, double C, double S, double W)
    {
        public bool IsIdentity => B == 0 && C == 0 && S == 0 && W == 0;
    }

    /// <summary>Un état d'historique : l'image de base et les réglages de couleur du moment.</summary>
    private sealed record State(BitmapSource Image, Adj Adjust);

    private string? _path;
    private BitmapSource _image;
    private readonly List<State> _undo = [], _redo = [];
    private Adj _adjCommitted;                 // réglages déjà inscrits dans l'historique
    private bool _syncingSliders;
    private readonly System.Windows.Threading.DispatcherTimer _adjHistoryTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private BitmapSource? _pixelsOf;           // image dont les pixels sont en cache
    private byte[] _basePixels = [];
    private int _previewVersion;
    private bool _previewBusy, _previewPending;
    private Tool _tool = Tool.Arrow;
    private Color _color = Palette[0];
    private Point _start;
    private bool _drawing;
    private Shape? _preview;
    private readonly List<Point> _penPoints = [];
    private int _stepNumber = 1;
    private TextBox? _textBox;
    private bool _dirty;
    private bool _syncingSize;

    public ImageEditorWindow(string path) : this(ImageUtil.Load(path)) { _path = path; UpdateTitle(); UpdateStatus(); }

    public ImageEditorWindow(BitmapSource image)
    {
        InitializeComponent();
        _image = Normalize(image);
        foreach (var c in Palette)
        {
            var rb = new RadioButton { Style = (Style)Resources["Swatch"], Background = new SolidColorBrush(c), Tag = c, IsChecked = c == _color, ToolTip = $"#{c.R:X2}{c.G:X2}{c.B:X2}" };
            rb.Checked += (_, _) => _color = (Color)rb.Tag;
            Swatches.Children.Add(rb);
        }
        _adjHistoryTimer.Tick += (_, _) => FlushAdjustHistory();
        ShowImage();
        UpdateTitle();
        PreviewKeyDown += OnKey;
        Closing += OnClosingEditor;
        WindowBackdropType = App.Backdrop;
        Wpf.Ui.Appearance.ApplicationThemeManager.Apply(this);
    }

    private static BitmapSource Normalize(BitmapSource src)
    {
        var b = ImageUtil.ToBgra(src);
        if (Math.Abs(b.DpiX - 96) > 0.1 || Math.Abs(b.DpiY - 96) > 0.1)
            b = ImageUtil.FromPixels(ImageUtil.GetPixels(b, out _), b.PixelWidth, b.PixelHeight);
        return b;
    }

    // ---------- Affichage ----------
    private void ShowImage()
    {
        RequestPreview();
        Surface.Width = _image.PixelWidth;
        Surface.Height = _image.PixelHeight;
        Overlay.Width = _image.PixelWidth;
        Overlay.Height = _image.PixelHeight;
        _syncingSize = true;
        WidthBox.Value = _image.PixelWidth;
        HeightBox.Value = _image.PixelHeight;
        _syncingSize = false;
        UndoBtn.IsEnabled = _undo.Count > 0;
        RedoBtn.IsEnabled = _redo.Count > 0;
        UpdateStatus();
    }

    private void UpdateTitle()
    {
        var name = _path is null ? "Image sans titre" : Path.GetFileName(_path);
        TitleBarControl.Title = (_dirty ? "● " : "") + name + " — Éditeur d'image";
        Title = TitleBarControl.Title;
    }

    private void UpdateStatus()
    {
        StatusLeft.Text = $"{_image.PixelWidth} × {_image.PixelHeight} px" + (_path is null ? "" : "   •   " + _path);
        StatusRight.Text = "Ctrl+Z annuler  •  Ctrl+S enregistrer  •  Ctrl+C copier";
    }

    private void Commit(BitmapSource next)
    {
        FlushAdjustHistory();
        PushUndo(new State(_image, _adjCommitted));
        _image = Normalize(next);
        _dirty = true;
        UpdateTitle();
        ShowImage();
    }

    private void PushUndo(State s)
    {
        _undo.Add(s);
        if (_undo.Count > 30) _undo.RemoveAt(0);
        _redo.Clear();
    }

    // ---------- Réglages de couleur en direct ----------
    private Adj CurrentAdj => new(BrightnessSlider.Value, ContrastSlider.Value, SaturationSlider.Value, WarmthSlider.Value);

    private void OnAdjustChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncingSliders || !IsLoaded) return;
        RequestPreview();
        // L'historique n'enregistre qu'une étape par geste (après une courte pause).
        _adjHistoryTimer.Stop();
        _adjHistoryTimer.Start();
    }

    private void OnSliderReset(object sender, MouseButtonEventArgs e)
    {
        if (sender is Slider s) s.Value = 0;
    }

    private void OnResetSliders(object s, RoutedEventArgs e) => SetSliders(default, recordHistory: true);

    private void SetSliders(Adj a, bool recordHistory)
    {
        _syncingSliders = true;
        BrightnessSlider.Value = a.B; ContrastSlider.Value = a.C; SaturationSlider.Value = a.S; WarmthSlider.Value = a.W;
        _syncingSliders = false;
        if (recordHistory) FlushAdjustHistory(); else _adjCommitted = a;
        RequestPreview();
    }

    private void FlushAdjustHistory()
    {
        _adjHistoryTimer.Stop();
        var now = CurrentAdj;
        if (now == _adjCommitted) return;
        PushUndo(new State(_image, _adjCommitted));
        _adjCommitted = now;
        _dirty = true;
        UpdateTitle();
        UndoBtn.IsEnabled = true;
        RedoBtn.IsEnabled = false;
    }

    private byte[] BasePixels()
    {
        if (!ReferenceEquals(_pixelsOf, _image))
        {
            _basePixels = ImageUtil.GetPixels(_image, out _);
            _pixelsOf = _image;
        }
        return _basePixels;
    }

    /// <summary>Met à jour l'aperçu ; le calcul se fait en arrière-plan et seul le dernier réglage compte.</summary>
    private void RequestPreview()
    {
        var adj = CurrentAdj;
        if (adj.IsIdentity)
        {
            _previewVersion++;
            Picture.Source = _image;
            return;
        }
        if (_previewBusy) { _previewPending = true; return; }
        _previewBusy = true;
        var img = _image;
        int ver = ++_previewVersion, w = img.PixelWidth, h = img.PixelHeight;
        var src = BasePixels();
        Task.Run(() => AdjustPixels(src, w, h, adj)).ContinueWith(t =>
        {
            _previewBusy = false;
            if (t.Exception is null && ver == _previewVersion && ReferenceEquals(img, _image))
                Picture.Source = ImageUtil.FromPixels(t.Result, w, h);
            if (_previewPending) { _previewPending = false; RequestPreview(); }
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>Image finale (réglages de couleur inclus), pour copier ou enregistrer.</summary>
    private BitmapSource Output()
    {
        CommitText();
        var adj = CurrentAdj;
        return adj.IsIdentity ? _image : ImageUtil.FromPixels(AdjustPixels(BasePixels(), _image.PixelWidth, _image.PixelHeight, adj), _image.PixelWidth, _image.PixelHeight);
    }

    private static byte[] AdjustPixels(byte[] src, int w, int h, Adj a)
    {
        double b = 1 + a.B / 100, c = 1 + a.C / 100, s = 1 + a.S / 100, warm = a.W * 0.3;
        // Luminosité et contraste : table de correspondance par canal.
        var lut = new double[256];
        for (int v = 0; v < 256; v++) lut[v] = ((v / 255.0 * b) - 0.5) * c * 255 + 127.5;
        var dst = new byte[src.Length];
        Parallel.For(0, h, y =>
        {
            int row = y * w * 4;
            for (int i = row, end = row + w * 4; i < end; i += 4)
            {
                double bl = lut[src[i]], g = lut[src[i + 1]], r = lut[src[i + 2]];
                double lum = 0.2126 * r + 0.7152 * g + 0.0722 * bl;
                r = lum + (r - lum) * s + warm;
                g = lum + (g - lum) * s;
                bl = lum + (bl - lum) * s - warm;
                dst[i] = (byte)Math.Clamp(bl, 0, 255);
                dst[i + 1] = (byte)Math.Clamp(g, 0, 255);
                dst[i + 2] = (byte)Math.Clamp(r, 0, 255);
                dst[i + 3] = src[i + 3];
            }
        });
        return dst;
    }

    // ---------- Outils ----------
    private void OnToolChecked(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string t }) _tool = Enum.Parse<Tool>(t);
        CommitText();
        if (Surface != null) Surface.Cursor = _tool == Tool.Text ? Cursors.IBeam : Cursors.Cross;
    }

    private double Thickness => ThicknessSlider.Value;

    private Point Clamp(Point p) => new(Math.Clamp(p.X, 0, _image.PixelWidth), Math.Clamp(p.Y, 0, _image.PixelHeight));

    private void OnSurfaceDown(object sender, MouseButtonEventArgs e)
    {
        if (_textBox is { IsMouseOver: true }) return;
        var p = Clamp(e.GetPosition(Overlay));
        if (_textBox is not null) { CommitText(); return; }

        switch (_tool)
        {
            case Tool.Text: StartText(p); return;
            case Tool.Number: Commit(Render(dc => DrawNumber(dc, p, _stepNumber++))); return;
        }
        _start = p;
        _drawing = true;
        _penPoints.Clear();
        _penPoints.Add(p);
        Surface.CaptureMouse();
    }

    private void OnSurfaceMove(object sender, MouseEventArgs e)
    {
        if (!_drawing) return;
        var p = Clamp(e.GetPosition(Overlay));
        if (_tool == Tool.Pen) _penPoints.Add(p);
        var geom = BuildGeometry(_start, p, out bool filled, out Brush? fill);
        if (_preview is null)
        {
            _preview = new System.Windows.Shapes.Path { IsHitTestVisible = false };
            Overlay.Children.Add(_preview);
        }
        var path = (System.Windows.Shapes.Path)_preview;
        path.Data = geom;
        if (_tool is Tool.Crop or Tool.Blur or Tool.Pixelate)
        {
            path.Stroke = Brushes.White; path.StrokeThickness = 1.5; path.StrokeDashArray = [4, 3];
            path.Fill = new SolidColorBrush(Color.FromArgb(50, 255, 255, 255));
        }
        else
        {
            path.Fill = filled ? fill : null;
            path.Stroke = filled ? null : new SolidColorBrush(_color);
            path.StrokeThickness = Thickness;
            path.StrokeLineJoin = PenLineJoin.Round;
            path.StrokeStartLineCap = path.StrokeEndLineCap = PenLineCap.Round;
        }
    }

    private void OnSurfaceUp(object sender, MouseButtonEventArgs e)
    {
        if (!_drawing) return;
        _drawing = false;
        Surface.ReleaseMouseCapture();
        Overlay.Children.Clear();
        _preview = null;
        var p = Clamp(e.GetPosition(Overlay));
        var r = new Rect(_start, p);
        bool tiny = r.Width < 3 && r.Height < 3;

        switch (_tool)
        {
            case Tool.Crop:
                if (tiny) return;
                var ir = ToInt(r);
                if (ir.Width > 1 && ir.Height > 1) Commit(ImageUtil.Crop(_image, ir));
                break;
            case Tool.Blur:
            case Tool.Pixelate:
                if (tiny) return;
                ApplyRegionEffect(ToInt(r), _tool == Tool.Blur);
                break;
            default:
                if (tiny && _tool != Tool.Pen) return;
                var geom = BuildGeometry(_start, p, out bool filled, out Brush? fill);
                var pen = new Pen(new SolidColorBrush(_color), Thickness) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
                Commit(Render(dc => dc.DrawGeometry(filled ? fill : null, filled ? null : pen, geom)));
                break;
        }
    }

    private Int32Rect ToInt(Rect r)
    {
        int x = (int)Math.Floor(r.X), y = (int)Math.Floor(r.Y);
        int w = Math.Min((int)Math.Ceiling(r.Width), _image.PixelWidth - x);
        int h = Math.Min((int)Math.Ceiling(r.Height), _image.PixelHeight - y);
        return new Int32Rect(x, y, Math.Max(1, w), Math.Max(1, h));
    }

    private Geometry BuildGeometry(Point a, Point b, out bool filled, out Brush? fill)
    {
        filled = false; fill = null;
        var r = new Rect(a, b);
        switch (_tool)
        {
            case Tool.Arrow:
                filled = true; fill = new SolidColorBrush(_color);
                return ArrowGeometry(a, b, Thickness);
            case Tool.Rect: return new RectangleGeometry(r, 2, 2);
            case Tool.Ellipse: return new EllipseGeometry(r);
            case Tool.Highlight:
                filled = true; fill = new SolidColorBrush(Color.FromArgb(90, _color.R, _color.G, _color.B));
                return new RectangleGeometry(r);
            case Tool.Pen:
                var sg = new StreamGeometry();
                using (var ctx = sg.Open())
                {
                    ctx.BeginFigure(_penPoints[0], false, false);
                    if (_penPoints.Count == 1) ctx.LineTo(new Point(_penPoints[0].X + 0.1, _penPoints[0].Y + 0.1), true, true);
                    else ctx.PolyLineTo(_penPoints.Skip(1).ToList(), true, true);
                }
                sg.Freeze();
                return sg;
            default: return new RectangleGeometry(r);
        }
    }

    private static Geometry ArrowGeometry(Point a, Point b, double t)
    {
        var d = b - a;
        double len = d.Length;
        if (len < 1) return Geometry.Empty;
        d /= len;
        var n = new Vector(-d.Y, d.X);
        double headLen = Math.Min(len * 0.6, Math.Max(16, t * 4.5));
        double headW = Math.Max(12, t * 3.6);
        double shaftW = Math.Max(2, t);
        var neck = b - d * headLen;
        var pts = new[]
        {
            a + n * (shaftW * 0.25), neck + n * (shaftW / 2), neck + n * (headW / 2), b,
            neck - n * (headW / 2), neck - n * (shaftW / 2), a - n * (shaftW * 0.25),
        };
        var sg = new StreamGeometry();
        using (var ctx = sg.Open())
        {
            ctx.BeginFigure(pts[0], true, true);
            ctx.PolyLineTo(pts.Skip(1).ToList(), true, true);
        }
        sg.Freeze();
        return sg;
    }

    private void DrawNumber(DrawingContext dc, Point p, int n)
    {
        double r = Math.Max(13, Thickness * 3.2);
        dc.DrawEllipse(new SolidColorBrush(_color), new Pen(Brushes.White, Math.Max(1.5, r / 9)), p, r, r);
        var text = new FormattedText(n.ToString(), CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal), r * 1.1,
            IsLight(_color) ? Brushes.Black : Brushes.White, 1.0);
        dc.DrawText(text, new Point(p.X - text.Width / 2, p.Y - text.Height / 2));
    }

    private static bool IsLight(Color c) => c.R * 0.299 + c.G * 0.587 + c.B * 0.114 > 160;

    private BitmapSource Render(Action<DrawingContext> draw)
    {
        int w = _image.PixelWidth, h = _image.PixelHeight;
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawImage(_image, new Rect(0, 0, w, h));
            draw(dc);
        }
        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        rtb.Freeze();
        return rtb;
    }

    // ---------- Texte ----------
    private double FontSizeForText => 12 + Thickness * 2.5;

    private void StartText(Point p)
    {
        _textBox = new TextBox
        {
            MinWidth = 60, FontSize = FontSizeForText, Foreground = new SolidColorBrush(_color),
            Background = new SolidColorBrush(Color.FromArgb(40, 0, 0, 0)), BorderThickness = new Thickness(1),
            BorderBrush = Brushes.White, AcceptsReturn = true, Padding = new Thickness(2), FontFamily = new FontFamily("Segoe UI"),
            Tag = p,
        };
        _textBox.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && Keyboard.Modifiers != ModifierKeys.Shift) { CommitText(); e.Handled = true; }
            else if (e.Key == Key.Escape) { Overlay.Children.Remove(_textBox); _textBox = null; e.Handled = true; }
        };
        Canvas.SetLeft(_textBox, p.X);
        Canvas.SetTop(_textBox, p.Y - FontSizeForText * 0.7);
        Overlay.Children.Add(_textBox);
        Dispatcher.BeginInvoke(() => { _textBox?.Focus(); Keyboard.Focus(_textBox); });
    }

    private void CommitText()
    {
        if (_textBox is null) return;
        var tb = _textBox;
        _textBox = null;
        Overlay.Children.Remove(tb);
        if (string.IsNullOrWhiteSpace(tb.Text)) return;
        var origin = new Point(Canvas.GetLeft(tb) + 4, Canvas.GetTop(tb) + 3);
        var color = ((SolidColorBrush)tb.Foreground).Color;
        var ft = new FormattedText(tb.Text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal), tb.FontSize, new SolidColorBrush(color), 1.0);
        Commit(Render(dc =>
        {
            // Contour léger pour rester lisible sur n'importe quel fond.
            var outline = ft.BuildGeometry(origin);
            dc.DrawGeometry(null, new Pen(new SolidColorBrush(IsLight(color) ? Color.FromArgb(160, 0, 0, 0) : Color.FromArgb(160, 255, 255, 255)), Math.Max(1.5, tb.FontSize / 12)) { LineJoin = PenLineJoin.Round }, outline);
            dc.DrawText(ft, origin);
        }));
    }

    // ---------- Effets (ImageSharp) ----------
    private void ApplyRegionEffect(Int32Rect r, bool blur)
    {
        using var img = ImageSharpBridge.ToImageSharp(_image);
        var rect = new ISRect(r.X, r.Y, r.Width, r.Height);
        int m = Math.Min(r.Width, r.Height);
        if (blur) img.Mutate(x => x.GaussianBlur(Math.Max(6f, m / 6f), rect));
        else img.Mutate(x => x.Pixelate(Math.Max(6, m / 10), rect));
        Commit(ImageSharpBridge.ToBitmapSource(img));
    }

    private void Apply(Action<IImageProcessingContext> op)
    {
        CommitText();
        using var img = ImageSharpBridge.ToImageSharp(_image);
        img.Mutate(op);
        Commit(ImageSharpBridge.ToBitmapSource(img));
    }

    private void OnRotateLeft(object s, RoutedEventArgs e) => Apply(x => x.Rotate(RotateMode.Rotate270));
    private void OnRotateRight(object s, RoutedEventArgs e) => Apply(x => x.Rotate(RotateMode.Rotate90));
    private void OnFlipH(object s, RoutedEventArgs e) => Apply(x => x.Flip(FlipMode.Horizontal));
    private void OnFlipV(object s, RoutedEventArgs e) => Apply(x => x.Flip(FlipMode.Vertical));
    private void OnGrayscale(object s, RoutedEventArgs e) => Apply(x => x.Grayscale());
    private void OnSepia(object s, RoutedEventArgs e) => Apply(x => x.Sepia());
    private void OnSharpen(object s, RoutedEventArgs e) => Apply(x => x.GaussianSharpen(1.2f));
    private void OnInvert(object s, RoutedEventArgs e) => Apply(x => x.Invert());

    private void OnWidthChanged(object sender, RoutedEventArgs e)
    {
        if (_syncingSize || KeepRatio.IsChecked != true || WidthBox.Value is not { } w) return;
        _syncingSize = true;
        HeightBox.Value = Math.Max(1, Math.Round(w * _image.PixelHeight / _image.PixelWidth));
        _syncingSize = false;
    }

    private void OnHeightChanged(object sender, RoutedEventArgs e)
    {
        if (_syncingSize || KeepRatio.IsChecked != true || HeightBox.Value is not { } h) return;
        _syncingSize = true;
        WidthBox.Value = Math.Max(1, Math.Round(h * _image.PixelWidth / _image.PixelHeight));
        _syncingSize = false;
    }

    private void OnResize(object s, RoutedEventArgs e)
    {
        int w = (int)(WidthBox.Value ?? _image.PixelWidth), h = (int)(HeightBox.Value ?? _image.PixelHeight);
        if (w < 1 || h < 1 || (w == _image.PixelWidth && h == _image.PixelHeight)) return;
        if (w > 20000 || h > 20000) return;
        Apply(x => x.Resize(w, h, KnownResamplers.Lanczos3));
    }

    // ---------- Annuler / enregistrer ----------
    private void OnUndo(object? s, RoutedEventArgs? e)
    {
        CommitText();
        FlushAdjustHistory();
        if (_undo.Count == 0) return;
        _redo.Add(new State(_image, _adjCommitted));
        Restore(_undo[^1]);
        _undo.RemoveAt(_undo.Count - 1);
    }

    private void OnRedo(object? s, RoutedEventArgs? e)
    {
        FlushAdjustHistory();
        if (_redo.Count == 0) return;
        _undo.Add(new State(_image, _adjCommitted));
        Restore(_redo[^1]);
        _redo.RemoveAt(_redo.Count - 1);
    }

    private void Restore(State st)
    {
        _image = st.Image;
        SetSliders(st.Adjust, recordHistory: false);
        _dirty = true;
        UpdateTitle();
        ShowImage();
    }

    private void OnCopy(object? s, RoutedEventArgs? e)
    {
        ImageUtil.CopyToClipboard(Output());
        StatusRight.Text = "Image copiée dans le presse-papiers.";
    }

    /// <summary>Épingle l'image telle qu'elle est (annotations comprises) par-dessus les autres fenêtres.</summary>
    private void OnPin(object? s, RoutedEventArgs? e)
    {
        PinWindow.Pin(Output(), null, _dirty ? null : _path);
        StatusRight.Text = "Image épinglée à l'écran (double-clic ou Échap pour la fermer).";
    }

    private void OnSave(object? s, RoutedEventArgs? e)
    {
        CommitText();
        if (_path is null || !IsWritableFormat(_path)) { OnSaveAs(s, e); return; }
        SaveTo(_path);
    }

    private void OnSaveAs(object? s, RoutedEventArgs? e)
    {
        CommitText();
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "PNG|*.png|JPEG|*.jpg|BMP|*.bmp|TIFF|*.tif|GIF|*.gif",
            FileName = _path is null ? $"Image_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}.png" : Path.GetFileNameWithoutExtension(_path) + "_modifiée.png",
            InitialDirectory = _path is null ? App.Settings.Capture.Folder : Path.GetDirectoryName(_path),
        };
        if (dlg.ShowDialog(this) != true) return;
        _path = dlg.FileName;
        SaveTo(_path);
    }

    private static bool IsWritableFormat(string p) => Path.GetExtension(p).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".tif" or ".tiff" or ".gif";

    private void SaveTo(string path)
    {
        try
        {
            FlushAdjustHistory();
            ImageUtil.Save(Output(), path, 92);
            _dirty = false;
            UpdateTitle();
            UpdateStatus();
            StatusRight.Text = "Enregistré.";
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show(this, "Impossible d'enregistrer : " + ex.Message, "ToolHub", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (_textBox is not null && _textBox.IsKeyboardFocusWithin) return;
        if (Keyboard.FocusedElement is TextBox or Wpf.Ui.Controls.NumberBox) return;
        var ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        var shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        if (ctrl && e.Key == Key.Z) { OnUndo(null, null); e.Handled = true; }
        else if (ctrl && e.Key == Key.Y) { OnRedo(null, null); e.Handled = true; }
        else if (ctrl && e.Key == Key.C) { OnCopy(null, null); e.Handled = true; }
        else if (ctrl && e.Key == Key.P) { OnPin(null, null); e.Handled = true; }
        else if (ctrl && shift && e.Key == Key.S) { OnSaveAs(null, null); e.Handled = true; }
        else if (ctrl && e.Key == Key.S) { OnSave(null, null); e.Handled = true; }
        else if (!ctrl)
        {
            string? tag = e.Key switch
            {
                Key.F => "Arrow", Key.R => "Rect", Key.E => "Ellipse", Key.P => "Pen", Key.H => "Highlight", Key.T => "Text",
                Key.N => "Number", Key.B => "Blur", Key.X => "Pixelate", Key.C => "Crop", _ => null,
            };
            if (tag is null) return;
            foreach (var rb in FindTools()) if ((string)rb.Tag == tag) rb.IsChecked = true;
            e.Handled = true;
        }
    }

    private IEnumerable<RadioButton> FindTools() => ToolsPanel.Children.OfType<RadioButton>();

    private void OnClosingEditor(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        CommitText();
        FlushAdjustHistory();
        if (!_dirty) return;
        var r = System.Windows.MessageBox.Show(this, "Enregistrer les modifications avant de fermer ?", "ToolHub", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        if (r == MessageBoxResult.Cancel) e.Cancel = true;
        else if (r == MessageBoxResult.Yes)
        {
            OnSave(null, null);
            if (_dirty) e.Cancel = true;
        }
    }
}
