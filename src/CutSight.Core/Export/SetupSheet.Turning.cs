using System.Globalization;
using CutSight.Core.Machining;
using CutSight.Core.Toolpaths;
using static CutSight.Core.Languages.Language;

namespace CutSight.Core.Export;

/// <summary>What the setup sheet of a lathe has of its own: the part in half section, its tools, operations and diameters.</summary>
public sealed partial class SetupSheet
{
    private static readonly PdfColour Cut = new(0.93, 0.94, 0.96), Skin = new(0.86, 0.88, 0.91), Clamp = new(0.90, 0.89, 0.86);

    /// <summary>As on a drawing: over the axis cut open, under it from outside. Surfaces have the colour of the tool that cut them.</summary>
    private void TurnedPicture(TurnedStock part)
    {
        const double height = 205, side = 34, under = 22;
        var bar = part.Bar;
        var held = LatheFixture.Pieces((_source.Clamping ?? SimpleFixture.None).On(_toolpath, bar), bar);
        double radius = bar.Diameter / 2;
        // Of what holds the part only as much as says where it is.
        double around = Math.Min(held.Count == 0 ? 0 : held.Max(p => p.Outline.Max(q => q.R)), 1.6 * radius);
        double tall = Math.Max(radius, around), extra = held.Count == 0 ? 0 : 0.15 * bar.Size.Z;
        double z0 = bar.Min.Z - extra, z1 = Math.Max(bar.Max.Z, 0);
        if (_source.Clamping?.Tailstock is { } tail)
            z1 = Math.Max(z1, Math.Min(tail.Rest + tail.Length + 5, bar.Max.Z + bar.Size.Z / 2));
        if (_source.Clamping?.SecondChuck is not null)
            z1 = Math.Max(z1, bar.Max.Z + extra);
        double scale = Math.Min((Inner - 2 * side) / (z1 - z0), (height - 2 * under) / (2 * tall));
        double left = Margin + (Inner - (z1 - z0) * scale) / 2, axis = _y + (height - 10) / 2, top = _y;
        (double X, double Y) At(double z, double r) => (left + (Math.Clamp(z, z0, z1) - z0) * scale, axis - Math.Clamp(r, -tall, tall) * scale);

        foreach (var piece in held)
        {
            foreach (int half in new[] { 1, -1 })
            {
                var outline = piece.Outline.Select(p => At(p.Z, half * p.R)).ToList();
                _page.Area(outline, Clamp);
                _page.Path(outline, 0.5, Quiet, closed: true);
            }
        }

        var surface = new TurnedSurface(part);
        foreach (var b in surface.Bands)
        {
            _page.Area([At(b.Z0, b.Inner0), At(b.Z1, b.Inner1), At(b.Z1, b.Outer1), At(b.Z0, b.Outer0)], Cut);
            _page.Area([At(b.Z0, 0), At(b.Z1, 0), At(b.Z1, -b.Outer1), At(b.Z0, -b.Outer0)], Skin);
        }
        foreach (var f in surface.Faces)
        {
            var colour = f.By < 0 ? Quiet : Darker(ColourOf(_toolpath.Moves[f.By].Tool));
            _page.Path([At(f.From.Z, f.From.R), At(f.To.Z, f.To.R)], f.By < 0 ? 0.6 : 1.5, colour);
            double low = Math.Min(f.From.R, f.To.R), high = Math.Max(f.From.R, f.To.R);
            if (f.Out.R < -1e-3 || !Outmost(f, high))
                continue;
            _page.Path([At(f.From.Z, -f.From.R), At(f.To.Z, -f.To.R)], 0.5, Ink);
            if (Math.Abs(f.Out.Z) > 0.99 && high - low > 0.02 * radius)
                _page.Path([At(f.From.Z, 0), At(f.From.Z, -low)], 0.4, Quiet); // from outside the edge of a shoulder goes right across
        }
        _page.Line(left - 8, axis, left + (z1 - z0) * scale + 8, axis, 0.4, Quiet, dashed: true);

        double far = z0 + (bar.Max.Z - z0);
        Across((At(bar.Min.Z, -radius).X, axis + radius * scale), (At(far, -radius).X, axis + radius * scale), L(bar.Size.Z), false);
        double beside = left + (z1 - z0) * scale + 14; // past the letter at the zero
        Across((beside, axis + radius * scale), (beside, axis - radius * scale), $"Ø{L(bar.Diameter)}", true);
        if (z0 <= 0 && z1 >= 0)
            Zero(At(0, 0), "Z", "X");
        _page.Frame(Margin, top, Inner, height, 0.6, Rule);
        _y += height + 2;

        // Seen from outside, not in a gap behind another ring.
        bool Outmost(TurnedFace f, double high)
        {
            int slice = Math.Clamp((int)Math.Round((f.From.Z - bar.Min.Z) / part.Step), 0, part.Slices - 1);
            return Enumerable.Range(Math.Max(0, slice - 1), 3).Any(i => i < part.Slices && part.RingsOf(i) is { Count: > 0 } rings && high >= rings[^1].Outer - 1e-3);
        }
    }

    private static PdfColour Darker(PdfColour c) => new(c.R * 0.72, c.G * 0.72, c.B * 0.72);

    private void TurningTools()
    {
        if (_tools.Count == 0)
            return;
        Section(T("Tools"));
        Table([new("T", 44), new(T("Tool"), 128), new(T("Comment"), 60, 0, true), new(T("Nose"), 40, 1), new(T("Tip"), 30, 1), new(T("Shank"), 44, 1), new(T("Stick-out"), 50, 1), new(T("Time"), 42, 1)],
            _tools.Select(number =>
            {
                var operations = _toolpath.Operations.Where(o => o.Tool == number).ToList();
                var tool = _toolpath.Tools.GetValueOrDefault(number) ?? _toolpath.ToolFor(_toolpath.ProgrammedMoves[operations[0].FirstProgramMove]);
                bool assumed = tool.Description == "assumed";
                var insert = tool.Turning;
                string name = insert is not null ? insert.Describe(_toolpath.InchUnits).Local
                    : $"Ø{L(tool.Diameter)} {tool.ShapeName.Local}" + (tool.Shape == ToolShape.Drill ? FormattableString.Invariant($" {tool.EffectivePointAngle:0.#}°") : "");
                return ((PdfColour?)ColourOf(number), (IReadOnlyList<Cell>)
                [
                    new Cell(FormattableString.Invariant($"T{number:00}"), Bold: true),
                    new Cell(name, assumed ? Warn : null),
                    new Cell(assumed ? T("size assumed") : tool.Description ?? "", assumed ? Warn : Quiet),
                    insert?.NoseRadius is double nose ? "R" + L(nose) : "-",
                    insert is null ? "-" : (insert.Tip ?? TurningOutline.DefaultTip(insert)).ToString(CultureInfo.InvariantCulture),
                    insert?.Shank is double shank ? L(shank) : "-",
                    (insert is null ? tool.StickOut : insert.StickOut) is double reach and > 0 ? L(reach) : "-",
                    Time(operations.Sum(o => Seconds(o.FirstMove, o.LastMove))),
                ]);
            }));
    }

    private void TurningOperations()
    {
        if (_toolpath.Operations.Count == 0)
            return;
        Section(T("Operations"));
        Table([new(T("No."), 34), new(T("Tool"), 60, 0, true), new(T("Lines"), 62), new("S", 104), new($"F {UnitName}/" + T("rev"), 70), new("Ø", 74), new("Z", 88), new(T("Time"), 42, 1)],
            _toolpath.Operations.Select((operation, i) =>
            {
                var (first, last) = Operation.LinesOf(_toolpath.Operations, i, _toolpath.ProgrammedMoves);
                var cuts = MovesOf(operation).Where(m => !m.IsRapid).ToList();
                var surface = cuts.Where(m => m.Turning is { SurfaceSpeed: > 0 }).Select(m => m.Turning!.SurfaceSpeed / (_toolpath.InchUnits ? 0.3048 : 1)).ToList();
                return ((PdfColour?)ColourOf(operation.Tool), (IReadOnlyList<Cell>)
                [
                    $"{operation.Number}",
                    (operation.Tool == 0 ? T("none") : FormattableString.Invariant($"T{operation.Tool:00}")) + (cuts.Exists(m => m.Second is not null) ? " · " + T("side 2") : ""),
                    Lines(first, last),
                    surface.Count > 0 ? $"G96 {Range(surface, "0")} {(_toolpath.InchUnits ? "ft/min" : "m/min")}" : Range(cuts.Select(m => m.SpindleSpeed), "0") + " " + T("rpm"),
                    Range(cuts.Select(m => (m.Turning is { Lead: > 0 } thread ? thread.Lead : m.Turning?.FeedPerTurn ?? 0) * Unit), _toolpath.InchUnits ? "0.####" : "0.###"),
                    cuts.Count == 0 ? "-" : Between(cuts.Max(m => 2 * Math.Max(Out(m, m.Start), Out(m, m.End))), Math.Max(0, cuts.Min(m => 2 * Math.Min(Out(m, m.Start), Out(m, m.End))))),
                    cuts.Count == 0 ? "-" : Between(cuts.Max(m => Math.Max(m.Start.Z, m.End.Z)), cuts.Min(m => Math.Min(m.Start.Z, m.End.Z))),
                    Time(Seconds(operation.FirstMove, operation.LastMove)),
                ]);
            }));

        // A driven tool goes round the part: as far out as it is.
        static double Out(Move move, Geometry.Vec3 p) => move.Driven is null ? p.X : Math.Sqrt(p.X * p.X + p.Y * p.Y);
        string Between(double high, double low) => L(high) == L(low) ? L(low) : $"{L(high)} … {L(low)}";
    }

    /// <summary>The diameters to measure on the finished part, with room for what is read off.</summary>
    private void Diameters()
    {
        const int most = 24;
        var all = _source.Turned is { } part ? TurnedDiameter.Find(part) : [];
        if (all.Count == 0)
            return;
        Section(T("Diameters of the part"));
        Table([new("Ø", 74), new("", 70), new("Z", 110), new(T("Length"), 60, 1), new("", 20), new(T("Tool"), 60, 0, true), new(T("Measured"), 90, 1)], all.Take(most).Select(d =>
        {
            int tool = _toolpath.Moves[d.By].Tool;
            return ((PdfColour?)ColourOf(tool), (IReadOnlyList<Cell>)
            [
                new Cell("Ø" + Round(d.Diameter), Bold: true), new Cell(d.Inside ? T("inside") : T("outside"), Quiet), $"{Round(d.To)} … {Round(d.From)}", Round(d.Length), "", FormattableString.Invariant($"T{tool:00}"), "",
            ]);
        }));

        // The part is cut in slices: more digits say nothing.
        string Round(double mm) => (Math.Round(mm * Unit, _toolpath.InchUnits ? 4 : 2) + 0.0).ToString("0.####", CultureInfo.InvariantCulture);
    }
}
