using System.Globalization;
using CutSight.Core.GCode;
using CutSight.Core.Machining;
using CutSight.Core.Setup;
using CutSight.Core.Toolpaths;

namespace CutSight.Desktop;

/// <summary>
/// A drawing with its sizes on it, each in a field that can be typed in. The program is in the drawing too, so that one sees where its cuts lie.
/// </summary>
internal sealed class SetupSketch : Panel
{
    private static readonly Pen Outline = Pen("#C9D2DE", 1.2), Plain = Pen("#8FA0B4", 1), Hot = Pen("#4FC3F7", 1.4), Cuts = Pen("#7FB8E8", 1), Zero = Pen("#5B8CF0", 1, 4, 3),
        AxisX = Pen("#FF7F7F", 1.6), AxisY = Pen("#6FDC86", 1.6), Middle = Pen("#AAAABB", 0.8, 8, 3, 2, 3), Jaw = Pen("#C9D2DE", 1), JawHit = Pen("#FF8A8A", 1), Table = Pen("#5B6676", 2),
        Bolt = Pen("#C9D2DE", 7), Nut = Pen("#C9D2DE", 6);
    private static readonly IBrush Material = PageParts.Brush("#2EB4C4D8"), JawFill = PageParts.Brush("#805A7896"), JawHitFill = PageParts.Brush("#99B84A46"), Words = PageParts.Brush("#9FB4D8");

    private readonly Action<SetupSketch, DrawingContext> _draw;

    public SetupSketch(double height, Action<SetupSketch, DrawingContext> draw)
    {
        (_draw, Height, Background, ClipToBounds, Margin) = (draw, height, PageParts.Brush("#99101319"), true, new Thickness(0, 0, 0, 6));
        Children.Add(_lines = new Lines(this));
    }

    private static Pen Pen(string colour, double width, params double[] dash)
    {
        var pen = new Pen(PageParts.Brush(colour), width) { LineJoin = PenLineJoin.Round };
        if (dash.Length > 0)
            pen.DashStyle = new DashStyle(dash, 0);
        return pen;
    }

    /// <summary>The size it is drawn for.</summary>
    private Size Room { get; set; }

    private DrawingGroup? _drawing;
    private readonly Dictionary<Control, Point> _places = [];
    private readonly Lines _lines;

    /// <summary>What is drawn, under the fields: a panel does not draw by itself.</summary>
    private sealed class Lines(SetupSketch sketch) : Control
    {
        public override void Render(DrawingContext context) => sketch._drawing?.Draw(context);
    }

    /// <summary>Draws again, with other values.</summary>
    public void Redraw() => InvalidateArrange();

    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (var child in Children)
            child.Measure(Size.Infinity);
        return new Size(0, Height);
    }

    // The drawing says where its fields go, so it is made here and only shown later.
    protected override Size ArrangeOverride(Size finalSize)
    {
        Room = finalSize;
        _places.Clear();
        _drawing = new DrawingGroup();
        if (Room.Width > 60)
        {
            using var context = _drawing.Open();
            _draw(this, context);
        }
        foreach (var child in Children)
            child.Arrange(child == _lines ? new Rect(finalSize) : new Rect(_places.GetValueOrDefault(child, new Point(-1000, 0)), child.DesiredSize));
        _lines.InvalidateVisual();
        return finalSize;
    }

    /// <summary>A field or a point with its middle here, kept inside the drawing.</summary>
    private void Put(Control? part, double x, double y)
    {
        if (part is null)
            return;
        double w = part.Width, h = part.Height;
        _places[part] = new Point(Math.Clamp(x - w / 2, 2, Math.Max(2, Room.Width - w - 2)), Math.Clamp(y - h / 2, 2, Math.Max(2, Room.Height - h - 2)));
    }

    private void Write(DrawingContext dc, string text, double x, double y) =>
        dc.DrawText(new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, 11, Words), new Point(x, y));

    /// <summary>A text with its middle on this height; before says how much of it is left of the place.</summary>
    private void WriteAt(DrawingContext dc, string text, double x, double y, double before)
    {
        var words = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, 11, Words);
        dc.DrawText(words, new Point(x - words.Width * before, y - words.Height / 2));
    }

    private static void Across(DrawingContext dc, Pen pen, double x1, double x2, double y, double from)
    {
        dc.DrawLine(pen, new(x1, from), new(x1, y + 4));
        dc.DrawLine(pen, new(x2, from), new(x2, y + 4));
        dc.DrawLine(pen, new(x1, y), new(x2, y));
    }

    private static void Down(DrawingContext dc, Pen pen, double x, double y1, double y2, double from)
    {
        double past = x < from ? -4 : 4;
        dc.DrawLine(pen, new(from, y1), new(x + past, y1));
        dc.DrawLine(pen, new(from, y2), new(x + past, y2));
        dc.DrawLine(pen, new(x, y1), new(x, y2));
    }

    private static Pen Of(bool hot) => hot ? Hot : Plain;

    // ---------------------------------------------------------------- the stock of a mill: from above and from the front

    /// <summary>What a drawing shows and which of its fields is being written in.</summary>
    internal sealed record Fields(NumberBox? A, NumberBox? B, NumberBox? C, string Hot = "");

    /// <param name="path">The feed moves from above, in program coordinates.</param>
    /// <param name="points">The nine points that the zero can be in, or none.</param>
    /// <param name="sizes">The sizes as text, where no field has them.</param>
    public static void DrawStock(SetupSketch s, DrawingContext dc, StockBox stock, Geometry? path, Fields fields, IReadOnlyList<ToggleButton> points,
        (string X, string Y, string Z)? sizes = null)
    {
        double wide = s.Room.Width, left = 78, room = wide - left - 34, high = 104;
        var size = stock.Size;
        double k = Math.Min(room / size.X, high / size.Y), w = size.X * k, d = size.Y * k, x = left + (room - w) / 2, y = 10 + (high - d) / 2;
        double X(double v) => x + (v - stock.Min.X) * k;
        double Y(double v) => y + d - (v - stock.Min.Y) * k;
        bool round = stock.Shape == StockShape.Cylinder, lying = stock.Shape == StockShape.Bar;
        if (round)
            dc.DrawEllipse(Material, Outline, new(x + w / 2, y + d / 2), w / 2, d / 2);
        else
            dc.DrawRectangle(Material, Outline, new Rect(x, y, w, d));
        if (path is not null)
        {
            using var clip = dc.PushClip(new Rect(x - 8, y - 8, w + 16, d + 16));
            DrawPath(dc, path, new Matrix(k, 0, 0, -k, X(0), Y(0)));
        }
        if (X(0) > 0 && X(0) < wide && Y(0) > 0 && Y(0) < high + 26)
        {
            Arrow(dc, AxisX, new(X(0), Y(0)), new(X(0) + 20, Y(0)));
            Arrow(dc, AxisY, new(X(0), Y(0)), new(X(0), Y(0) - 20));
            dc.DrawEllipse(PageParts.Brush("#FFFFFF"), null, new(X(0), Y(0)), 2.5, 2.5);
        }
        Across(dc, Of(fields.Hot == "x" || (round && fields.Hot == "d")), x, x + w, y + d + 11, y + d + 4);
        s.Put(fields.A, x + w / 2, y + d + 25);
        if (!round)
        {
            Down(dc, Of(fields.Hot == (lying ? "d" : "y")), x - 11, y, y + d, x - 4);
            s.Put(fields.B, x - 46, y + d / 2);
        }
        for (int i = 0; i < points.Count; i++)
            s.Put(points[i], x + w * (i % 3) / 2, y + d - d * (i / 3) / 2);

        double low = 186, front = 24, top = low - 2, zero = top + front * Math.Clamp(stock.Max.Z / size.Z, -0.4, 1.4);
        dc.DrawRectangle(Material, Outline, new Rect(x, top, w, front));
        dc.DrawLine(Zero, new(x - 8, zero), new(x + w + 10, zero));
        s.Write(dc, "Z0", Math.Min(x + w + 13, wide - 18), zero - 8);
        Down(dc, Of(fields.Hot == "z"), x - 11, top, top + front, x - 4);
        s.Put(fields.C, x - 46, top + front / 2);
        if (sizes is var (along, deep, tall)) // no fields: they are not for changing
        {
            s.WriteAt(dc, along, x + w / 2, y + d + 21, 0.5);
            s.WriteAt(dc, deep, x - 18, y + d / 2, 1);
            s.WriteAt(dc, tall, x - 18, top + front / 2, 1);
        }
    }

    private static void Arrow(DrawingContext dc, Pen pen, Point from, Point to)
    {
        dc.DrawLine(pen, from, to);
        var way = new Vector(to.X - from.X, to.Y - from.Y).Normalize();
        var side = new Vector(-way.Y, way.X);
        dc.DrawLine(pen, to, to - way * 5 + side * 3);
        dc.DrawLine(pen, to, to - way * 5 - side * 3);
    }

    // ---------------------------------------------------------------- the bar of a lathe

    /// <param name="path">The feed moves with Z to the right and X up, in program coordinates.</param>
    public static void DrawBar(SetupSketch s, DrawingContext dc, StockBox bar, Geometry? path, Fields fields)
    {
        double left = 78, room = s.Room.Width - left - 24, high = 66, length = bar.Size.Z;
        double k = Math.Min(room / length, high / bar.Diameter), w = length * k, h = bar.Diameter * k, x = left + (room - w) / 2, y = 34 + (high - h) / 2, mid = y + h / 2;
        double Z(double v) => x + (v - bar.Min.Z) * k;
        dc.DrawRectangle(Material, Outline, new Rect(x, y, w, h));
        if (bar.Bore > 0)
        {
            double r = bar.Bore / 2 * k;
            dc.DrawLine(Zero, new(x, mid - r), new(x + w, mid - r));
            dc.DrawLine(Zero, new(x, mid + r), new(x + w, mid + r));
        }
        DrawPath(dc, path, new Rect(x - 6, y - 6, w + 12, h + 12), k, Z(0), mid);
        dc.DrawLine(Middle, new(x - 10, mid), new(x + w + 12, mid));
        dc.DrawLine(Zero, new(Z(0), y - 12), new(Z(0), y + h + 8));
        s.Write(dc, "Z0", Z(0) - 18, y - 17);
        Across(dc, Of(fields.Hot == "z"), x, x + w, y + h + 12, y + h + 4);
        s.Put(fields.A, x + w / 2, y + h + 27);
        Down(dc, Of(fields.Hot == "d"), x - 11, y, y + h, x - 4);
        s.Put(fields.B, x - 46, mid);
        s.Put(fields.C, x + w - 6, 16);
    }

    /// <summary>The moves at another size, with lines as thin as ever.</summary>
    private static void DrawPath(DrawingContext dc, Geometry path, Matrix place)
    {
        var drawn = path.Clone();
        drawn.Transform = new MatrixTransform(place);
        dc.DrawGeometry(null, Cuts, drawn);
    }

    private static void DrawPath(DrawingContext dc, Geometry? path, Rect clip, double k, double zeroX, double zeroY)
    {
        if (path is null)
            return;
        using var only = dc.PushClip(clip);
        foreach (int way in new[] { -1, 1 }) // both sides of the axis
        {
            DrawPath(dc, path, new Matrix(k, 0, 0, way * k, zeroX, zeroY));
        }
    }

    // ---------------------------------------------------------------- what holds it

    public static void DrawVise(SetupSketch s, DrawingContext dc, StockBox stock, Vise vise, bool hit, double? deepest, Fields fields)
    {
        double w = Math.Min(150, s.Room.Width - 190), x = (s.Room.Width - w) / 2 - 34, y = 18, height = stock.Size.Z, k = 60 / height, h = 60;
        double grip = Math.Clamp(vise.Top - stock.Min.Z, 0, height * 1.2) * k;
        dc.DrawRectangle(Material, Outline, new Rect(x, y, w, h));
        var (pen, fill) = hit ? (JawHit, JawHitFill) : (Jaw, JawFill);
        dc.DrawRectangle(fill, pen, new Rect(x - 32, y + h - grip, 32, grip + 14));
        dc.DrawRectangle(fill, pen, new Rect(x + w, y + h - grip, 32, grip + 14));
        dc.DrawRectangle(fill, pen, new Rect(x - 44, y + h + 14, w + 88, 9));
        if (deepest is double z && z < stock.Max.Z)
        {
            double line = y + (stock.Max.Z - Math.Max(z, stock.Min.Z)) * k;
            dc.DrawLine(Cuts, new(x + 6, line), new(x + w - 6, line));
            s.Write(dc, FormattableString.Invariant($"Z{z:0.##}"), x + w / 2 - 12, line - 16);
        }
        Down(dc, Of(fields.Hot == "grip"), x + w + 42, y + h - grip, y + h, x + w + 34);
        s.Put(fields.A, x + w + 82, y + h - grip / 2);
    }

    public static void DrawClamp(SetupSketch s, DrawingContext dc, StrapClamp clamp, bool hit, Fields fields)
    {
        double k = Math.Min(1.5, 110 / Math.Max(clamp.Length - clamp.Over, 1)), over = Math.Min(clamp.Over * k, 90), length = clamp.Length * k, x = s.Room.Width / 2, y = 74, thick = Math.Clamp(clamp.Height * 1.3, 6, 32);
        dc.DrawRectangle(Material, Outline, new Rect(x, y, s.Room.Width - x - 26, 38));
        var (pen, fill) = hit ? (JawHit, JawHitFill) : (Jaw, JawFill);
        dc.DrawRectangle(fill, pen, new Rect(x + over - length, y - thick, length, thick));
        dc.DrawRectangle(fill, pen, new Rect(x + over - length, y, 16 * k, 38));
        double bolt = x - (length - over - 16 * k) / 2;
        dc.DrawLine(Bolt, new(bolt, y - thick - 14), new(bolt, y + 38));
        dc.DrawLine(Nut, new(bolt - 10, y - thick - 4), new(bolt + 10, y - thick - 4));
        dc.DrawLine(Table, new(20, y + 40), new(s.Room.Width - 14, y + 40));
        Across(dc, Of(fields.Hot == "over"), x, x + over, y - thick - 10, y - thick - 3);
        s.Put(fields.A, x + over / 2 + 14, y - thick - 26);
        Down(dc, Of(fields.Hot == "height"), x + over + 14, y - thick, y, x + over + 4);
        s.Put(fields.B, x + over + 52, y - thick / 2);
    }

    /// <param name="path">As for <see cref="DrawBar"/>.</param>
    public static void DrawChuck(SetupSketch s, DrawingContext dc, StockBox bar, Chuck? chuck, Tailstock? tail, Chuck? second, bool chuckHit, bool tailHit, bool secondHit, Geometry? path, Fields fields)
    {
        double mid = 62, end = chuck?.Face ?? bar.Min.Z, jaws = Math.Min(chuck?.JawLength ?? 30, 40) * 1.5, x0 = 34, x = chuck is null ? 40 : x0 + jaws, room = s.Room.Width - x - (tail is not null ? 78 : second is not null ? 62 : 24);
        double k = Math.Min(room / Math.Max(bar.Max.Z - end, 1), 60 / bar.Diameter), r = bar.Diameter / 2 * k, right = x + (bar.Max.Z - end) * k;
        if (chuck is not null)
        {
            var (pen, fill) = chuckHit ? (JawHit, JawHitFill) : (Jaw, JawFill);
            dc.DrawRectangle(fill, pen, new Rect(6, mid - 56, x0 - 6, 112));
            foreach (int way in new[] { -1, 1 })
            {
                double a = mid + way * r, b = mid + way * Math.Min(r + 12, 44), c = mid + way * Math.Min(r + 26, 52);
                var jaw = new StreamGeometry();
                using (var g = jaw.Open())
                {
                    g.Outline([new(x0, a), new(x, a), new(x, b), new(x - jaws * 0.45, b), new(x - jaws * 0.45, c), new(x0, c)]);
                }
                dc.DrawGeometry(fill, pen, jaw);
            }
        }
        dc.DrawRectangle(Material, Outline, new Rect(chuck is null ? x : x0, mid - r, right - (chuck is null ? x : x0), 2 * r));
        DrawPath(dc, path, new Rect(x - 20, mid - r - 6, right - x + 24, 2 * r + 12), k, x - end * k, mid);
        if (tail is not null)
        {
            var (pen, fill) = tailHit ? (JawHit, JawHitFill) : (Jaw, JawFill);
            double at = x + (tail.Rest - end) * k - 6;
            var centre = new StreamGeometry();
            using (var g = centre.Open())
            {
                g.Outline([new(at, mid), new(at + 14, mid - 7), new(at + 32, mid - 7), new(at + 32, mid - 21), new(at + 60, mid - 21), new(at + 60, mid + 21), new(at + 32, mid + 21), new(at + 32, mid + 7), new(at + 14, mid + 7)]);
            }
            dc.DrawGeometry(fill, pen, centre);
        }
        if (second is not null)
        {
            // Its jaws come over the part from the right; what stands out behind the part is cut short.
            var (pen, fill) = secondHit ? (JawHit, JawHitFill) : (Jaw, JawFill);
            double from = Math.Clamp(x + (second.Face - end) * k, x + 6, right + 20), to = Math.Max(right + 10, Math.Min(from + (second.JawLength ?? 0) * k, right + 34));
            double on = (second.Holds ?? bar.Diameter) / 2 * k;
            foreach (int way in new[] { -1, 1 })
                dc.DrawRectangle(fill, pen, new Rect(new Point(from, mid + way * (on + 1)), new Point(to, mid + way * Math.Min(r + 16, 50))));
            dc.DrawRectangle(fill, pen, new Rect(to, mid - 56, 22, 112));
            if (fields.Hot == "hz")
                Across(dc, Hot, from, right, mid - 60, mid - r - 5);
        }
        if (chuck is null)
            return;
        Across(dc, Of(fields.Hot == "out"), x, right, mid + 56, mid + r + 5);
        s.Put(fields.A, (x + right) / 2, mid + 73);
    }

    /// <summary>The chuck of a rotary table from above, at the end of the bar that it holds.</summary>
    /// <param name="path">The feed moves from above.</param>
    public static void DrawTableChuck(SetupSketch s, DrawingContext dc, StockBox bar, Chuck chuck, bool hit, Geometry? path, Fields fields)
    {
        double mid = 62, jaws = Math.Min(chuck.JawLength ?? 30, 40) * 1.5, body = 34, wide = s.Room.Width, stands = Math.Max(TableChuck.StandsOut(chuck, bar), 1);
        double k = Math.Min((wide - body - jaws - 24) / stands, 60 / bar.Size.Y), r = bar.Size.Y / 2 * k, length = stands * k;
        // Drawn with the chuck at the left, and turned over for the other side.
        bool over = chuck.AtRight;
        double X(double x) => over ? wide - x : x;
        Rect Box(double x0, double x1, double y0, double y1) => new(new Point(X(x0), y0), new Point(X(x1), y1));
        double x = body + jaws;
        var (pen, fill) = hit ? (JawHit, JawHitFill) : (Jaw, JawFill);
        dc.DrawRectangle(fill, pen, Box(6, body, mid - 56, mid + 56));
        foreach (int way in new[] { -1, 1 })
        {
            double a = mid + way * r, b = mid + way * Math.Min(r + 12, 44), c = mid + way * Math.Min(r + 26, 52);
            var jaw = new StreamGeometry();
            using (var g = jaw.Open())
            {
                g.Outline([new(X(body), a), new(X(x), a), new(X(x), b), new(X(x - jaws * 0.45), b), new(X(x - jaws * 0.45), c), new(X(body), c)]);
            }
            dc.DrawGeometry(fill, pen, jaw);
        }
        dc.DrawRectangle(Material, Outline, Box(body, x + length, mid - r, mid + r));
        if (path is not null)
        {
            using var clip = dc.PushClip(Box(x - 20, x + length + 4, mid - r - 6, mid + r + 6));
            DrawPath(dc, path, new Matrix(k, 0, 0, -k, X(x) - chuck.Face * k, mid + (bar.Min.Y + bar.Max.Y) / 2 * k));
        }
        Across(dc, Of(fields.Hot == "out"), Math.Min(X(x), X(x + length)), Math.Max(X(x), X(x + length)), mid + 56, mid + r + 5);
        s.Put(fields.A, X(x + length / 2), mid + 73);
    }

    // ---------------------------------------------------------------- the program, for the drawings

    /// <summary>The feed moves as thin lines: from above, or for a lathe with Z to the right and X up. Null when there is nothing to show, or far too much.</summary>
    public static Geometry? Path(Toolpath path)
    {
        const int Most = 6000;
        var cuts = path.Moves.Where(m => !m.IsRapid && !m.NotCutting && m.Frame is null).ToList();
        if (cuts.Count is 0 or > 200_000)
            return null;
        int every = Math.Max(1, cuts.Count / Most);
        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            for (int i = 0; i < cuts.Count; i += every)
            {
                var points = cuts[i].IsArc ? ArcMath.Tessellate(cuts[i], 0.05) : [cuts[i].Start, cuts[i].End];
                g.BeginFigure(P(points[0]), false);
                foreach (var p in points.Skip(1))
                    g.LineTo(P(p));
                g.EndFigure(false);
            }
        }
        return geometry;

        Point P(CutSight.Core.Geometry.Vec3 p) => path.IsTurning ? new(p.Z, Math.Sqrt(p.X * p.X + p.Y * p.Y)) : new(p.X, p.Y);
    }
}
