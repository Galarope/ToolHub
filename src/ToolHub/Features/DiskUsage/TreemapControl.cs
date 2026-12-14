using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ToolHub.Core;

namespace ToolHub.Features.DiskUsage;

/// <summary>
/// Carte proportionnelle (treemap « squarifiée ») des sous-dossiers d'un dossier. Les 8 plus gros sous-dossiers
/// gardent une couleur fixe, les autres sont gris. Survol : infobulle. Clic : entrer dans le dossier.
/// </summary>
public sealed class TreemapControl : FrameworkElement
{
    // Palette catégorielle validée (version thème sombre), ordre fixe.
    private static readonly Color[] Slots =
    [
        C("#338ced"), C("#e76624"), C("#00a888"), C("#d28e05"), C("#e24d8b"), C("#0aac23"), C("#9887ef"), C("#eb6263"),
    ];
    private static readonly Color Other = C("#5c5c66");
    private static Color C(string hex) => (Color)ColorConverter.ConvertFromString(hex);

    public static readonly DependencyProperty NodeProperty = DependencyProperty.Register(nameof(Node), typeof(DirNode), typeof(TreemapControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, (d, _) => ((TreemapControl)d).Invalidate()));

    public DirNode? Node { get => (DirNode?)GetValue(NodeProperty); set => SetValue(NodeProperty, value); }

    public event EventHandler<DirNode>? NodeClicked;

    private readonly List<(Rect rect, DirNode node, Color color)> _cells = [];
    private Size _layoutSize;
    private int _hover = -1;
    private readonly ToolTip _tip = new() { Placement = System.Windows.Controls.Primitives.PlacementMode.Mouse };

    public TreemapControl()
    {
        ToolTip = _tip;
        ToolTipService.SetInitialShowDelay(this, 0);
        ToolTipService.SetBetweenShowDelay(this, 0);
        Cursor = Cursors.Hand;
        ClipToBounds = true;
    }

    private void Invalidate() { _layoutSize = default; _hover = -1; InvalidateVisual(); }

    private void Layout(Size size)
    {
        _cells.Clear();
        _layoutSize = size;
        var node = Node;
        if (node is null || node.Size <= 0 || size.Width < 4 || size.Height < 4) return;

        var items = node.Children.Where(c => c.Size > 0).Take(300).ToList();
        if (node.FilesSize > 0)
            items.Add(new DirNode { Name = $"(fichiers de ce dossier : {node.FileCount})", FullPath = node.FullPath, Parent = node, Size = node.FilesSize, IsFilesBucket = true });
        items = items.OrderByDescending(i => i.Size).ToList();
        double total = items.Sum(i => (double)i.Size);
        if (total <= 0) return;

        double scale = size.Width * size.Height / total;
        var areas = items.Select(i => i.Size * scale).ToList();
        var rects = new List<Rect>();
        Squarify(areas, new Rect(0, 0, size.Width, size.Height), rects);
        int slot = 0;
        for (int i = 0; i < rects.Count; i++)
        {
            var n = items[i];
            var color = n.IsFilesBucket || slot >= Slots.Length ? Other : Slots[slot];
            if (!n.IsFilesBucket) slot++;
            _cells.Add((rects[i], n, color));
        }
    }

    /// <summary>Algorithme « squarified » (Bruls, Huizing, van Wijk).</summary>
    private static void Squarify(List<double> areas, Rect r, List<Rect> output)
    {
        int i = 0;
        while (i < areas.Count)
        {
            double side = Math.Min(r.Width, r.Height);
            if (side <= 0) { for (; i < areas.Count; i++) output.Add(new Rect(r.X, r.Y, 0, 0)); return; }
            var row = new List<double> { areas[i] };
            int j = i + 1;
            while (j < areas.Count)
            {
                var test = new List<double>(row) { areas[j] };
                if (Worst(test, side) > Worst(row, side)) break;
                row = test; j++;
            }
            double sum = row.Sum();
            if (r.Width >= r.Height)
            {
                double w = sum / r.Height, y = r.Y;
                foreach (var a in row) { double h = a / w; output.Add(new Rect(r.X, y, w, h)); y += h; }
                r = new Rect(r.X + w, r.Y, Math.Max(0, r.Width - w), r.Height);
            }
            else
            {
                double h = sum / r.Width, x = r.X;
                foreach (var a in row) { double w = a / h; output.Add(new Rect(x, r.Y, w, h)); x += w; }
                r = new Rect(r.X, r.Y + h, r.Width, Math.Max(0, r.Height - h));
            }
            i = j;
        }
    }

    private static double Worst(List<double> row, double side)
    {
        double s = row.Sum(), max = row.Max(), min = row.Min();
        double s2 = side * side;
        return Math.Max(s2 * max / (s * s), s * s / (s2 * min));
    }

    protected override void OnRender(DrawingContext dc)
    {
        var size = new Size(ActualWidth, ActualHeight);
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(size));
        if (_layoutSize != size) Layout(size);
        var typeface = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        for (int i = 0; i < _cells.Count; i++)
        {
            var (rect, node, color) = _cells[i];
            // Interstice de 2 px entre les cases (couleur de surface).
            var inner = new Rect(rect.X + 1, rect.Y + 1, Math.Max(0, rect.Width - 2), Math.Max(0, rect.Height - 2));
            if (inner.Width <= 0 || inner.Height <= 0) continue;
            var fill = i == _hover ? Lighten(color, 0.18) : color;
            dc.DrawRoundedRectangle(new SolidColorBrush(fill), null, inner, 4, 4);
            if (inner.Width > 70 && inner.Height > 34)
            {
                var name = new FormattedText(node.Name, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, 12, Brushes.White, dpi)
                { MaxTextWidth = inner.Width - 12, MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis };
                dc.DrawText(name, new Point(inner.X + 6, inner.Y + 5));
                var sz = new FormattedText(Format.Bytes(node.Size), CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                    new Typeface("Segoe UI"), 11, new SolidColorBrush(Color.FromArgb(220, 255, 255, 255)), dpi)
                { MaxTextWidth = inner.Width - 12, MaxLineCount = 1 };
                dc.DrawText(sz, new Point(inner.X + 6, inner.Y + 21));
            }
        }
    }

    private static Color Lighten(Color c, double f) =>
        Color.FromRgb((byte)(c.R + (255 - c.R) * f), (byte)(c.G + (255 - c.G) * f), (byte)(c.B + (255 - c.B) * f));

    private int HitTest(Point p) => _cells.FindIndex(c => c.rect.Contains(p));

    protected override void OnMouseMove(MouseEventArgs e)
    {
        int i = HitTest(e.GetPosition(this));
        if (i == _hover) return;
        _hover = i;
        if (i >= 0)
        {
            var n = _cells[i].node;
            double pct = Node is { Size: > 0 } parent ? 100.0 * n.Size / parent.Size : 0;
            _tip.Content = n.IsFilesBucket
                ? $"{n.Name}\n{Format.Bytes(n.Size)} ({pct:0.#} %)"
                : $"{n.Name}\n{Format.Bytes(n.Size)} ({pct:0.#} %)  •  {Format.Number(n.TotalFiles)} fichiers\nCliquez pour ouvrir ce dossier";
            _tip.IsOpen = true;
        }
        else _tip.IsOpen = false;
        InvalidateVisual();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        _hover = -1;
        _tip.IsOpen = false;
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        int i = HitTest(e.GetPosition(this));
        if (i >= 0 && !_cells[i].node.IsFilesBucket && _cells[i].node.Children.Count + _cells[i].node.FileCount > 0)
            NodeClicked?.Invoke(this, _cells[i].node);
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        _layoutSize = default;
    }
}
