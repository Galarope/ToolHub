using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Wpf.Ui.Appearance;

namespace ToolHub.Features.Dashboard;

public sealed record BarPoint(DateTime Day, long Value, string Tooltip);

/// <summary>
/// Histogramme simple (une série) : barres fines aux extrémités arrondies posées sur la ligne de base,
/// grille discrète, étiquettes clairsemées, infobulle au survol d'une colonne entière.
/// </summary>
public sealed class BarChart : FrameworkElement
{
    public static readonly DependencyProperty PointsProperty = DependencyProperty.Register(nameof(Points), typeof(IReadOnlyList<BarPoint>), typeof(BarChart),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public IReadOnlyList<BarPoint>? Points { get => (IReadOnlyList<BarPoint>?)GetValue(PointsProperty); set => SetValue(PointsProperty, value); }

    private int _hover = -1;
    private readonly ToolTip _tip = new() { Placement = System.Windows.Controls.Primitives.PlacementMode.Mouse };
    private const double Left = 36, Bottom = 22, Top = 8;

    public BarChart()
    {
        ToolTip = _tip;
        ToolTipService.SetInitialShowDelay(this, 0);
        ToolTipService.SetBetweenShowDelay(this, 0);
        ApplicationThemeManager.Changed += (_, _) => InvalidateVisual();
        Core.ThemePalette.Changed += (_, _) => InvalidateVisual();
    }

    private static bool Dark => ApplicationThemeManager.GetAppTheme() != ApplicationTheme.Light;
    private Brush Res(string key, Color fallback) => TryFindResource(key) as Brush ?? new SolidColorBrush(fallback);

    private (double step, double max) Scale()
    {
        long max = Points is { Count: > 0 } p ? p.Max(x => x.Value) : 0;
        if (max <= 0) return (1, 4);
        double raw = max / 4.0;
        double mag = Math.Pow(10, Math.Floor(Math.Log10(raw)));
        double step = new[] { 1, 2, 5, 10 }.Select(m => m * mag).First(s => s >= raw);
        step = Math.Max(1, Math.Ceiling(step));
        return (step, step * 4);
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));
        var pts = Points;
        if (pts is null || pts.Count == 0 || w < Left + 20 || h < Bottom + Top + 10) return;

        var textBrush = Res("TextFillColorSecondaryBrush", Colors.Gray);
        var gridBrush = Res("DividerStrokeColorDefaultBrush", Color.FromArgb(40, 128, 128, 128));
        // Barres à la couleur d'accentuation choisie.
        var series = Res("AccentFillColorDefaultBrush", (Color)ColorConverter.ConvertFromString(Dark ? "#338ced" : "#257de0"));
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var tf = new Typeface("Segoe UI");

        double plotW = w - Left, plotH = h - Bottom - Top;
        var (step, max) = Scale();

        // Grille horizontale discrète + valeurs de l'axe
        var gridPen = new Pen(gridBrush, 1);
        for (int i = 0; i <= 4; i++)
        {
            double y = Math.Round(Top + plotH - plotH * i / 4) + 0.5;
            dc.DrawLine(gridPen, new Point(Left, y), new Point(w, y));
            var ft = new FormattedText((step * i).ToString("0", CultureInfo.CurrentCulture), CultureInfo.CurrentCulture, FlowDirection.LeftToRight, tf, 11, textBrush, dpi);
            dc.DrawText(ft, new Point(Left - 8 - ft.Width, y - ft.Height / 2));
        }

        double slot = plotW / pts.Count;
        double barW = Math.Max(2, Math.Min(22, slot - 4));
        for (int i = 0; i < pts.Count; i++)
        {
            double x = Left + slot * i + (slot - barW) / 2;
            if (i == _hover)
                dc.DrawRoundedRectangle(Res("SubtleFillColorSecondaryBrush", Color.FromArgb(25, 128, 128, 128)), null, new Rect(Left + slot * i, Top, slot, plotH), 4, 4);
            double bh = pts[i].Value <= 0 ? 0 : Math.Max(3, plotH * pts[i].Value / max);
            if (bh > 0)
            {
                // Coins arrondis en haut uniquement : la barre reste ancrée sur la ligne de base.
                var r = new Rect(x, Top + plotH - bh, barW, bh);
                var g = new StreamGeometry();
                double rad = Math.Min(4, Math.Min(barW / 2, bh));
                using (var ctx = g.Open())
                {
                    ctx.BeginFigure(new Point(r.Left, r.Bottom), true, true);
                    ctx.LineTo(new Point(r.Left, r.Top + rad), false, false);
                    ctx.ArcTo(new Point(r.Left + rad, r.Top), new Size(rad, rad), 0, false, SweepDirection.Clockwise, false, false);
                    ctx.LineTo(new Point(r.Right - rad, r.Top), false, false);
                    ctx.ArcTo(new Point(r.Right, r.Top + rad), new Size(rad, rad), 0, false, SweepDirection.Clockwise, false, false);
                    ctx.LineTo(new Point(r.Right, r.Bottom), false, false);
                }
                g.Freeze();
                dc.DrawGeometry(series, null, g);
            }
            // Étiquettes de dates clairsemées (une par semaine + la dernière)
            if ((pts.Count - 1 - i) % 7 == 0)
            {
                var label = i == pts.Count - 1 ? "Auj." : pts[i].Day.ToString("dd/MM");
                var ft = new FormattedText(label, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, tf, 11, textBrush, dpi);
                dc.DrawText(ft, new Point(Left + slot * i + slot / 2 - ft.Width / 2, Top + plotH + 5));
            }
        }
        // Ligne de base
        dc.DrawLine(new Pen(textBrush, 1) { DashStyle = DashStyles.Solid }, new Point(Left, Math.Round(Top + plotH) + 0.5), new Point(w, Math.Round(Top + plotH) + 0.5));
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var pts = Points;
        if (pts is null || pts.Count == 0) return;
        var p = e.GetPosition(this);
        double slot = (ActualWidth - Left) / pts.Count;
        int i = p.X < Left ? -1 : Math.Min(pts.Count - 1, (int)((p.X - Left) / slot));
        if (i == _hover) return;
        _hover = i;
        if (i >= 0) { _tip.Content = pts[i].Tooltip; _tip.IsOpen = true; }
        else _tip.IsOpen = false;
        InvalidateVisual();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        _hover = -1;
        _tip.IsOpen = false;
        InvalidateVisual();
    }
}
