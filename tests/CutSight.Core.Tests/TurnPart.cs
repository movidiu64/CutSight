using System.Globalization;
using System.Text;
using CutSight.Core.Geometry;
using static CutSight.Core.Tests.RandomParts;

namespace CutSight.Core.Tests;

/// <summary>
/// The contour of a turned part made up at random, outside or in a bore, and the programs that rough and finish it with a cycle.
/// Points are (Z, X as a radius), seen with Z to the right and X up.
/// </summary>
internal sealed class TurnPart
{
    internal enum Cycle { G71, G72, G73 }

    /// <summary>A block of the contour: where it goes, the arc or the corner in it, and the sides that it makes.</summary>
    private sealed record Block(P2 To, P2? Center = null, bool Ccw = false, double Corner = 0, bool Round = false);

    private readonly Random _random;
    private readonly List<Block> _blocks = [];

    public TurnPart(int seed, Cycle cycle, bool inside)
    {
        _random = new Random(seed * 7919 + 13);
        (Kind, Inside) = (cycle, inside);
        Pockets = cycle != Cycle.G72 && Chance(0.4);
        Nose = Chance(0.6) ? Chance(0.5) ? 0.4 : 0.8 : 0;
        LeftX = Chance(0.7) ? Number(0.1, 0.5) : 0;
        LeftZ = Chance(0.6) && !Pockets ? Number(0.05, 0.3) : 0; // in pockets an allowance in Z would cut one of the walls
        Depth = Number(0.8, 3);
        Times = _random.Next(2, 6);

        // Built for an outside, from the face to the chuck; its height grows (but in pockets) and is turned over for a bore.
        double height = 0;
        var at = new P2(Clearance, 0);
        double last = 0; // the direction of the block before: 0 along, 1 across, 2 other
        var blocks = new List<Block>();
        void Add(Block block, double way)
        {
            blocks.Add(block);
            (at, last, height) = (block.To, way, block.To.Y);
        }
        Add(new Block(new P2(-Number(3, 8), 0)), 0);
        int count = _random.Next(4, 9);
        for (int i = 0; i < count; i++)
        {
            double along = Number(3, 9), up = Number(2.5, 5), radius = Number(2, 5);
            switch (_random.Next(Pockets ? 8 : 6))
            {
                case 0 when last != 0:
                    Add(new Block(at + new P2(-along, 0)), 0);
                    break;
                case 1 when last != 1:
                    Add(new Block(at + new P2(0, up)), 1);
                    break;
                case 2: // a cone
                    Add(new Block(at + new P2(-along, up)), 2);
                    break;
                case 3: // a quarter in the corner, from along to across
                    Add(new Block(at + new P2(-radius, radius), at + new P2(0, radius), false), 2);
                    break;
                case 4: // a quarter round an edge, from across to along
                    Add(new Block(at + new P2(-radius, radius), at + new P2(-radius, 0), true), 2);
                    break;
                case 5: // a part of a round edge
                    double from = Number(0.1, 0.6), to = Number(0.9, 1.4);
                    radius *= 2;
                    P2 Arm(double a) => new P2(Math.Cos(a), Math.Sin(a)) * radius;
                    var center = Rounded(at - Arm(from));
                    var end = Rounded(center + Arm(to));
                    // The centre from the rounded ends, so that both are as far from it.
                    Add(new Block(end, Middle(at, end, radius, true), true), 2);
                    break;
                case 6 when height > 3: // down behind a shoulder
                    Add(new Block(at + new P2(-along, -Math.Min(height - 0.5, along * Number(0.2, 0.7)))), 2);
                    break;
                case 7: // a hollow
                    double wide = Number(4, 8), r = wide * Number(0.95, 1.6);
                    var over = at + new P2(-wide, 0);
                    if (height > 2.5)
                        Add(new Block(over, Middle(at, over, r, false), false), 2);
                    break;
            }
        }
        if (last == 1)
            Add(new Block(at + new P2(-Number(3, 6), 0)), 0);
        double top = blocks.Max(b => b.To.Y) + Number(2.5, 5);
        Add(new Block(new P2(at.X, top)), 1);

        // Corners between lines that are long enough for them.
        for (int i = 0; i + 1 < blocks.Count; i++)
        {
            if (blocks[i].Center is null && blocks[i + 1].Center is null && Chance(0.4))
                blocks[i] = blocks[i] with { Corner = Number(0.9, 1.2), Round = Chance(0.5) };
        }

        Length = -at.X;
        double low = inside ? Number(20, 28) : Number(5, 15); // a bore has room for the whole insert
        (Near, StartAt) = inside ? (Math.Round(low + top, 3), low) : (low, Math.Round(low + top, 3));
        P2 Placed(P2 p) => new(Math.Round(p.X, 4), Math.Round(inside ? Near - p.Y : Near + p.Y, 4));
        var placed = blocks.Select(b => b with { To = Placed(b.To), Center = b.Center is { } c ? Placed(c) : null, Ccw = b.Ccw != inside }).ToList();
        var first = new P2(Clearance, Near);
        if (cycle == Cycle.G72)
        {
            // From the chuck to the face, and out past it.
            var ends = placed.Select(b => b.To).Prepend(first).ToList();
            for (int i = placed.Count - 1; i >= 0; i--)
                _blocks.Add(new Block(ends[i], placed[i].Center, !placed[i].Ccw, i > 0 ? placed[i - 1].Corner : 0, i > 0 && placed[i - 1].Round));
            First = ends[^1];
        }
        else
        {
            _blocks.AddRange(placed);
            First = first;
        }
        Sides = [.. SidesOf()];
        // Where the tool may go: from the contour over the start point and in front of the face.
        double far = StartAt + (inside ? -50 : 50), front = 50;
        P2[] around = [new P2(-Length, far), new P2(front, far), new P2(front, Near)];
        _air = [.. Sides.SelectMany(s => Enumerable.Range(0, 64).Select(i => RandomProgramTests.On(s, i / 64.0))), Sides[^1].To,
            .. cycle == Cycle.G72 ? around.Reverse() : around];
    }

    private const double Clearance = 2;
    private readonly List<P2> _air;

    public Cycle Kind { get; }
    public bool Inside { get; }
    public bool Pockets { get; }

    /// <summary>Of the finishing tool, cut with G41 / G42; 0 is a sharp one without them.</summary>
    public double Nose { get; }
    public double LeftX { get; }
    public double LeftZ { get; }
    public double Depth { get; }
    public int Times { get; }
    public double Length { get; }

    /// <summary>The radius at the face, and the one that the cycle starts from, a little off the bar.</summary>
    public double Near { get; }
    public double StartAt { get; }

    /// <summary>Where the first block of the figure goes.</summary>
    public P2 First { get; }

    public IReadOnlyList<Side> Sides { get; }

    /// <summary>On which side of the sides the tool is: +1 left, −1 right.</summary>
    public int Air => Inside != (Kind == Cycle.G72) ? 1 : -1;

    public double Bar => Inside ? StartAt + 2 : StartAt - 2;

    private bool Chance(double p) => _random.NextDouble() < p;
    private double Number(double from, double to) => Math.Round(from + _random.NextDouble() * (to - from), 3);
    private static P2 Rounded(P2 p) => new(Math.Round(p.X, 4), Math.Round(p.Y, 4));

    private static P2 Middle(P2 a, P2 b, double radius, bool ccw)
    {
        var chord = b - a;
        double away = Math.Sqrt(radius * radius - chord.Length * chord.Length / 4) * (ccw ? 1 : -1);
        return a + chord * 0.5 + new P2(-chord.Y, chord.X).Normalized * away;
    }

    private IEnumerable<Side> SidesOf()
    {
        var at = First;
        for (int i = 0; i < _blocks.Count; i++)
        {
            var block = _blocks[i];
            if (block.Corner == 0)
            {
                yield return new Side(at, block.To, block.Center, block.Ccw);
                at = block.To;
                continue;
            }
            var (d1, d2) = ((block.To - at).Normalized, (_blocks[i + 1].To - block.To).Normalized);
            double cross = d1.X * d2.Y - d1.Y * d2.X, turn = Math.Atan2(Math.Abs(cross), d1.X * d2.X + d1.Y * d2.Y);
            double cut = block.Round ? block.Corner * Math.Tan(turn / 2) : block.Corner;
            var (from, to) = (block.To - d1 * cut, block.To + d2 * cut);
            yield return new Side(at, from, null, false);
            yield return new Side(from, to, block.Round ? from + new P2(-d1.Y, d1.X) * (block.Corner * Math.Sign(cross)) : null, cross > 0);
            at = to;
        }
    }

    /// <summary>How far a point is from the contour: above zero where the tool takes the material away.</summary>
    public double Away(P2 p)
    {
        bool air = false;
        for (int i = 0; i < _air.Count; i++)
        {
            var (a, b) = (_air[i], _air[(i + 1) % _air.Count]);
            if (a.Y > p.Y != b.Y > p.Y && p.X < a.X + (p.Y - a.Y) / (b.Y - a.Y) * (b.X - a.X))
                air = !air;
        }
        double distance = Sides.Min(s => RandomProgramTests.Distance(p, s));
        return air ? distance : -distance;
    }

    // ---------------------------------------------------------------- the program

    /// <summary>How the program is written: with G20 in inches, or in G code system B, where G91 makes X and Z increments and U and W are none.</summary>
    internal enum Form { Plain, Inch, SystemB }

    private Form _form;

    private string N(double v) => _form == Form.Inch ? (v / 25.4 + 0.0).ToString("0.0#####", CultureInfo.InvariantCulture) : (v + 0.0).ToString("0.0###", CultureInfo.InvariantCulture);

    /// <summary>The program; without <paramref name="finish"/> only the roughing.</summary>
    /// <param name="noseInFigure">G41 / G42 stands in the figure, for both tools, as programs for Haas have it.</param>
    public string Program(bool haas, bool finish, bool noseInFigure = false, Form form = Form.Plain)
    {
        _form = form;
        string absolute = form == Form.SystemB ? "G90 " : "";
        var text = new StringBuilder();
        string Tool(int number) => haas ? $"T{number}{number:00}" : $"T{number:00}{number:00}";
        string side = Air > 0 ? "G41" : "G42", kind = Inside ? " ID" : "";
        int Tenths(double nose) => (int)Math.Round(nose * 10);
        text.Append($"({Tool(1)} VNMG1604{Tenths(noseInFigure ? Nose : 0):00}{kind})\n({Tool(2)} VNMG1604{Tenths(Nose):00}{kind})\n");
        text.Append(form == Form.Inch ? "G20\n" : form == Form.SystemB ? "G21 G90\n" : "").Append($"{Tool(1)}\nG97 S1000 M3\nG0 Z{N(Clearance + 10)}\nX{N(2 * StartAt)}\nZ{N(Clearance)}\n");
        double sign = Inside ? -1 : 1, u = 2 * sign * LeftX;
        string left = $"U{N(u)} W{N(LeftZ)}";
        double far = sign * Math.Round(Math.Min(Math.Abs(StartAt - Near), Inside ? StartAt - 14 : 100), 1);
        text.Append((Kind, haas) switch
        {
            (Cycle.G71, false) => $"G71 U{N(Depth)} R{N(0.5)}\nG71 P10 Q20 {left} F{N(0.2)}\n",
            (Cycle.G72, false) => $"G72 W{N(Depth)} R{N(0.5)}\nG72 P10 Q20 {left} F{N(0.2)}\n",
            (Cycle.G73, false) => $"G73 U{N(far)} W{N(1)} R{Times}\nG73 P10 Q20 {left} F{N(0.2)}\n",
            (Cycle.G71, true) => $"G71 P10 Q20 {left} D{N(Depth)} F{N(0.2)}\n",
            (Cycle.G72, true) => $"G72 P10 Q20 {left} D{N(Depth)} F{N(0.2)}\n",
            _ => $"G73 P10 Q20 {left} I{N(far)} K{N(1)} D{Times} F{N(0.2)}\n",
        });
        text.Append($"N10 {absolute}G0 ").Append(noseInFigure && Nose > 0 ? side + " " : "").Append(Kind switch
        {
            Cycle.G72 => $"Z{N(First.X)}",
            Cycle.G71 when !Pockets => $"X{N(2 * First.Y)}",
            _ => $"X{N(2 * First.Y)} Z{N(First.X)}",
        }).Append('\n');
        Figure(text, haas);
        if (noseInFigure && Nose > 0)
            text.Append("G40 ");
        if (finish)
        {
            text.Append($"{absolute}G0 Z{N(Clearance + 20)}\n{Tool(2)}\nG97 S1000 M3\nG0 X{N(2 * StartAt)}\n");
            text.Append(Nose > 0 && !noseInFigure ? $"{side} Z{N(Clearance)}\n" : $"Z{N(Clearance)}\n").Append("G70 P10 Q20\n");
        }
        text.Append($"{absolute}G40 G0 Z{N(Clearance + 20)}\nM30\n");
        return text.ToString();
    }

    private void Figure(StringBuilder text, bool haas)
    {
        var random = new Random((int)(Near * 1000));
        var at = First;
        for (int i = 0; i < _blocks.Count; i++)
        {
            var block = _blocks[i];
            bool alongX = Math.Abs(block.To.X - at.X) < 1e-9, alongZ = Math.Abs(block.To.Y - at.Y) < 1e-9;
            string x = random.Next(3) == 0 ? $"U{N(2 * (block.To.Y - at.Y))}" : $"X{N(2 * block.To.Y)}";
            string z = random.Next(3) == 0 ? $"W{N(block.To.X - at.X)}" : $"Z{N(block.To.X)}";
            string mode = "";
            if (_form == Form.SystemB)
            {
                bool step = random.Next(3) == 0;
                mode = step ? "G91 " : "G90 ";
                (x, z) = step ? ($"X{N(2 * (block.To.Y - at.Y))}", $"Z{N(block.To.X - at.X)}") : ($"X{N(2 * block.To.Y)}", $"Z{N(block.To.X)}");
            }
            string to = alongX ? x : alongZ ? z : x + " " + z;
            if (i == _blocks.Count - 1)
                text.Append("N20 ");
            text.Append(mode);
            if (block.Center is { } center)
            {
                string arc = random.Next(2) == 0 ? $"I{N(center.Y - at.Y)} K{N(center.X - at.X)}" : $"R{N((center - at).Length)}";
                text.Append($"{(block.Ccw ? "G3" : "G2")} {x} {z} {arc}\n");
            }
            else
            {
                text.Append($"G1 {to}");
                if (block.Corner > 0)
                {
                    var next = _blocks[i + 1].To - block.To;
                    bool square = alongX && Math.Abs(next.Y) < 1e-9 || alongZ && Math.Abs(next.X) < 1e-9;
                    if (square && (haas || random.Next(2) == 0))
                    {
                        double signed = block.Corner * Math.Sign(alongX ? next.X : next.Y);
                        text.Append($" {(block.Round ? "R" : alongX ? "K" : "I")}{N(signed)}");
                    }
                    else
                    {
                        text.Append($" ,{(block.Round ? "R" : "C")}{N(block.Corner)}");
                    }
                }
                if (i % 3 == 0)
                    text.Append($" F{N(0.1)}");
                text.Append('\n');
            }
            at = block.To;
        }
    }
}
