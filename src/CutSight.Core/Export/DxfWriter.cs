using System.Globalization;
using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Export;

/// <summary>A set of moves to write on one DXF layer, with an AutoCAD colour number (1 red … 7 white).</summary>
public sealed record DxfLayer(string Name, IReadOnlyList<Move> Moves, int Color = 7);

/// <summary>
/// Writes moves as a DXF drawing (AutoCAD R12, ASCII, millimetres, seen from above, everything at Z 0 so
/// the entities join): straight moves as
/// LINE, arcs in the XY plane as ARC (a full circle as CIRCLE) with their exact centre and radius, so
/// the drawing can be dimensioned and reused as it was programmed. Arcs in other planes become short
/// lines. Rapids are left out unless asked for.
/// </summary>
public static class DxfWriter
{
    public static void Write(TextWriter writer, IEnumerable<DxfLayer> layers, bool includeRapids = false)
    {
        var list = layers.ToList();
        void Pair(int code, string value)
        {
            writer.Write(code.ToString(CultureInfo.InvariantCulture).PadLeft(3));
            writer.Write("\r\n");
            writer.Write(value);
            writer.Write("\r\n");
        }
        void Number(int code, double value) => Pair(code, value.ToString("0.0#########", CultureInfo.InvariantCulture));

        Pair(0, "SECTION");
        Pair(2, "HEADER");
        Pair(9, "$ACADVER");
        Pair(1, "AC1009");
        Pair(0, "ENDSEC");

        Pair(0, "SECTION");
        Pair(2, "TABLES");
        Pair(0, "TABLE");
        Pair(2, "LTYPE");
        Pair(70, "1");
        Pair(0, "LTYPE");
        Pair(2, "CONTINUOUS");
        Pair(70, "0");
        Pair(3, "Solid line");
        Pair(72, "65");
        Pair(73, "0");
        Number(40, 0);
        Pair(0, "ENDTAB");
        Pair(0, "TABLE");
        Pair(2, "LAYER");
        Pair(70, list.Count.ToString(CultureInfo.InvariantCulture));
        foreach (var layer in list)
        {
            Pair(0, "LAYER");
            Pair(2, LayerName(layer.Name));
            Pair(70, "0");
            Pair(62, layer.Color.ToString(CultureInfo.InvariantCulture));
            Pair(6, "CONTINUOUS");
        }
        Pair(0, "ENDTAB");
        Pair(0, "ENDSEC");

        Pair(0, "SECTION");
        Pair(2, "ENTITIES");
        foreach (var layer in list)
        {
            string name = LayerName(layer.Name);
            foreach (var move in layer.Moves)
            {
                if (move.IsRapid && !includeRapids)
                    continue;
                if (move.IsArc && move.IsLevel)
                {
                    double radius = Math.Sqrt(Square(move.Start.X - move.Center.X) + Square(move.Start.Y - move.Center.Y));
                    double sweep = ArcMath.Sweep(move);
                    if (Math.Abs(sweep) >= 2 * Math.PI - 1e-9)
                    {
                        Pair(0, "CIRCLE");
                        Pair(8, name);
                        Point(10, move.Center);
                        Number(40, radius);
                        continue;
                    }
                    double a = Degrees(move.Start, move.Center), b = Degrees(move.End, move.Center);
                    // DXF arcs run counter-clockwise from the start angle to the end angle.
                    var (from, to) = move.Kind == MoveKind.ArcCounterClockwise ? (a, b) : (b, a);
                    Pair(0, "ARC");
                    Pair(8, name);
                    Point(10, move.Center);
                    Number(40, radius);
                    Number(50, from);
                    Number(51, to);
                }
                else if (move.IsArc)
                {
                    var points = ArcMath.Tessellate(move, 0.005);
                    for (int i = 1; i < points.Count; i++)
                        Line(name, points[i - 1], points[i]);
                }
                else if (Math.Abs(move.End.X - move.Start.X) > 1e-9 || Math.Abs(move.End.Y - move.Start.Y) > 1e-9)
                {
                    Line(name, move.Start, move.End); // straight up or down is a point from above: left out
                }
            }
        }
        Pair(0, "ENDSEC");
        Pair(0, "EOF");

        void Line(string name, Vec3 from, Vec3 to)
        {
            Pair(0, "LINE");
            Pair(8, name);
            Point(10, from);
            Point(11, to);
        }

        void Point(int code, Vec3 p)
        {
            Number(code, p.X);
            Number(code + 10, p.Y);
            Number(code + 20, 0); // a plan: all at one height, so lines and arcs meet
        }
    }

    private static double Square(double v) => v * v;

    private static double Degrees(Vec3 point, Vec3 centre)
    {
        double angle = Math.Atan2(point.Y - centre.Y, point.X - centre.X) * 180 / Math.PI;
        return angle < 0 ? angle + 360 : angle;
    }

    /// <summary>DXF layer names: letters, digits, '-', '_' and '$' only.</summary>
    private static string LayerName(string name)
    {
        var chars = name.Trim().Select(ch => char.IsLetterOrDigit(ch) && ch < 128 || ch is '-' or '_' or '$' ? char.ToUpperInvariant(ch) : '_').ToArray();
        return chars.Length == 0 ? "0" : new string(chars);
    }
}
