using System.Windows;
using System.Windows.Media;

namespace CutSight.App;

/// <summary>What is drawn over the 3D view while something is set: arrows to pull, dimensions, labels. The viewer works out where they are.</summary>
internal sealed class HandleLayer : FrameworkElement
{
    /// <summary>A line on the screen.</summary>
    internal readonly record struct Stroke(Point From, Point To, Pen Pen);

    /// <summary>An arrow with two heads; the hot one is under the mouse or pulled.</summary>
    internal readonly record struct Arrow(Point At, Vector Way, Brush Colour, bool Hot);

    /// <summary>A place that is marked; the hot one is looked at.</summary>
    internal readonly record struct Dot(Point At, Brush Colour, bool Hot);

    internal enum LabelKind { Size, Hot, Name, Error }

    internal readonly record struct Label(string Text, Point At, LabelKind Kind);

    private static readonly Brush Plate = PageParts.Brush("#E6181C24"), HotPlate = PageParts.Brush("#4FC3F7"), ErrorPlate = PageParts.Brush("#E6B3312C"), White = Brushes.White, Dark = PageParts.Brush("#0C1622");
    private static readonly Pen Rim = Thin("#80101319", 1.2), PlateEdge = Thin("#50FFFFFF", 1), Glow = Thin("#FFFFFF", 1.6);
    private static readonly Typeface Face = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    private IReadOnlyList<Stroke> _strokes = [];
    private IReadOnlyList<Arrow> _arrows = [];
    private IReadOnlyList<Label> _labels = [];
    private IReadOnlyList<Dot> _dots = [];

    /// <summary>Half the length of an arrow, in pixels.</summary>
    public const double Reach = 25;

    private static Pen Thin(string colour, double width)
    {
        var pen = new Pen(PageParts.Brush(colour), width);
        pen.Freeze();
        return pen;
    }

    public void Show(IReadOnlyList<Stroke> strokes, IReadOnlyList<Arrow> arrows, IReadOnlyList<Label> labels, IReadOnlyList<Dot> dots)
    {
        if (strokes.Count + arrows.Count + labels.Count + _strokes.Count + _arrows.Count + _labels.Count + dots.Count + _dots.Count == 0)
            return;
        (_strokes, _arrows, _labels, _dots) = (strokes, arrows, labels, dots);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        foreach (var (from, to, pen) in _strokes)
            dc.DrawLine(pen, from, to);
        foreach (var dot in _dots)
            dc.DrawEllipse(dot.Colour, dot.Hot ? Glow : Rim, dot.At, dot.Hot ? 7 : 4.5, dot.Hot ? 7 : 4.5);
        foreach (var arrow in _arrows)
            Draw(dc, arrow);
        foreach (var label in _labels)
        {
            var text = Words(label.Text, label.Kind == LabelKind.Hot ? Dark : White);
            var plate = new Rect(label.At.X - text.Width / 2 - 6, label.At.Y - text.Height / 2 - 2, text.Width + 12, text.Height + 4);
            if (label.Kind != LabelKind.Name)
                dc.DrawRoundedRectangle(label.Kind switch { LabelKind.Hot => HotPlate, LabelKind.Error => ErrorPlate, _ => Plate }, PlateEdge, plate, 4, 4);
            dc.DrawText(text, new Point(label.At.X - text.Width / 2, label.At.Y - text.Height / 2));
        }
    }

    private FormattedText Words(string text, Brush colour) =>
        new(text, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Face, 12, colour, VisualTreeHelper.GetDpi(this).PixelsPerDip);

    private static void Draw(DrawingContext dc, Arrow arrow)
    {
        var (way, side) = (arrow.Way, new Vector(-arrow.Way.Y, arrow.Way.X));
        double reach = arrow.Hot ? Reach + 3 : Reach;
        Point P(double along, double across) => arrow.At + way * along + side * across;
        var shape = new StreamGeometry();
        using (var g = shape.Open())
        {
            g.BeginFigure(P(reach, 0), true, true);
            g.PolyLineTo([P(reach - 13, 8), P(reach - 13, 3), P(13 - reach, 3), P(13 - reach, 8), P(-reach, 0), P(13 - reach, -8), P(13 - reach, -3), P(reach - 13, -3), P(reach - 13, -8)], true, true);
        }
        dc.DrawGeometry(arrow.Colour, arrow.Hot ? Glow : Rim, shape);
    }
}
