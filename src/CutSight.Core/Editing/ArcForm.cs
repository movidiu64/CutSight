using System.Globalization;
using System.Text.RegularExpressions;
using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Editing;

/// <summary>
/// Arcs written the other way: with their centre (I J K) instead of the radius (R), or with the radius instead of
/// the centre. The numbers come from the path as it was read. An arc that would not run the same stays as it is.
/// </summary>
public static class ArcForm
{
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    /// <summary>R of an arc: not a corner (,R).</summary>
    private static readonly Regex Radius = new(@"(?<![A-Z,]|,\s)R\s*(?<value>[-+]?(?:\d+\.?\d*|\.\d+))", Options);
    private static readonly Regex Centre = new(@"(?<![A-Z])[IJK]\s*(?<value>[-+]?(?:\d+\.?\d*|\.\d+))", Options);
    private static readonly Regex Variable = new(@"(?<![A-Z])[RIJK]\s*[-+]?\s*[#\[]", Options);
    private static readonly Regex Turns = new(@"(?<![A-Z])[LP]\s*\d", Options);

    /// <summary>An arc this close to half a circle, in degrees, is not written with R: its centre would hang on the last digit.</summary>
    private const double NearHalf = 5;

    /// <summary>R → I J K.</summary>
    public static ProgramEdit ToCentres(string program, InterpreterOptions? options = null) => Run(program, options, toCentres: true);

    /// <summary>I J K → R.</summary>
    public static ProgramEdit ToRadius(string program, InterpreterOptions? options = null) => Run(program, options, toCentres: false);

    private static ProgramEdit Run(string program, InterpreterOptions? options, bool toCentres)
    {
        string[] before = ProgramEdit.Split(program);
        if (ProgramEdit.IsKlartext(before))
            return ProgramEdit.Refuse(program, "Klartext writes arcs in its own way (CC with C, CR, CT): they are not converted.");
        var path = ProgramEdit.Read(before, options);
        if (path.IsWireEdm)
            return ProgramEdit.Refuse(program, "Arcs of wire EDM programs are not converted: R is a corner there on some controls.");

        if (path.IsTurning)
            return ProgramEdit.Refuse(program, ProgramEdit.NotForLathes);
        if (ProgramEdit.SpacedNumber(path) is { } spaced)
            return ProgramEdit.Refuse(program, spaced);

        var moves = path.ProgrammedMoves.Where(m => m.IsArc).GroupBy(m => m.Line).ToDictionary(g => g.Key, g => g.ToList());
        var notes = new List<EditNote>();
        string[] after = [.. before];
        for (int i = 0; i < before.Length; i++)
        {
            if (!moves.TryGetValue(i, out var arcs))
                continue;
            string code = ProgramEdit.Code(before[i], false);
            bool written = toCentres ? Radius.IsMatch(code) : Centre.IsMatch(code);
            if (!written)
            {
                if (Variable.IsMatch(code))
                    notes.Add(new EditNote(i, "It takes its values from variables: left as it is."));
                continue;
            }
            LocalText? why = Variable.IsMatch(code) ? "it takes values from variables"
                : toCentres ? WriteCentre(ref after[i], code, arcs, path) : WriteRadius(ref after[i], code, arcs, path);
            if (why is not null)
                notes.Add(new EditNote(i, $"Left as it is: {why}."));
        }

        // The proof: the same path. An arc that comes out different (a corner before it, a rotated or mirrored
        // system) goes back to what it was.
        for (int round = 0; ; round++)
        {
            var now = ProgramEdit.Read(after, options).ProgrammedMoves;
            var was = path.ProgrammedMoves;
            var wrong = new HashSet<int>();
            for (int k = 0; k < Math.Min(now.Count, was.Count); k++)
            {
                if (!PathCheck.Same(was[k], now[k]))
                    wrong.Add(was[k].Line);
            }
            wrong.RemoveWhere(l => l >= after.Length || after[l] == before[l]);
            if (wrong.Count == 0)
            {
                LocalText? difference = PathCheck.Same(path, ProgramEdit.Read(after, options)) ?? ProgramEdit.CheckSkipped(before, after, path, options, options, PathCheck.Same);
                return difference is null ? ProgramEdit.Between(program, before, after, notes)
                    : ProgramEdit.Refuse(program, $"The program would not run the same path ({difference}): nothing is changed.");
            }
            foreach (int line in wrong)
            {
                after[line] = before[line];
                notes.Add(new EditNote(line, "Left as it is: it would not run the same arc (a corner beside it, or a rotated or scaled system)."));
            }
        }
    }

    private static LocalText? WriteCentre(ref string line, string code, List<Move> arcs, Toolpath path)
    {
        double unit = path.InchUnits ? 25.4 : 1;
        int decimals = path.InchUnits ? 4 : 3;
        bool absolute = path.ArcCentresAbsolute;
        var (first, second) = arcs[0].Plane switch { Plane.XY => ('I', 'J'), Plane.ZX => ('I', 'K'), _ => ('J', 'K') };
        double Of(Vec3 v, char letter) => letter switch { 'I' => v.X, 'J' => v.Y, _ => v.Z };

        string? text = null;
        string gap = Regex.IsMatch(code, @"\d\s+[A-Z]", Options) ? " " : "";
        foreach (var arc in arcs)
        {
            var centre = absolute ? arc.Center : arc.Center - arc.Start;
            string a = ProgramEdit.Number(Of(centre, first) / unit, decimals), b = ProgramEdit.Number(Of(centre, second) / unit, decimals);
            // A distance of nothing need not be written, a place must be.
            string words = absolute ? $"{first}{a}{gap}{second}{b}"
                : a == "0." ? $"{second}{b}" : b == "0." ? $"{first}{a}" : $"{first}{a}{gap}{second}{b}";
            if (text is not null && text != words)
                return "it runs more than once, with another centre each time";
            text = words;
        }
        var r = Radius.Match(code);
        line = line[..r.Index] + text + line[(r.Index + r.Length)..];
        return null;
    }

    private static LocalText? WriteRadius(ref string line, string code, List<Move> arcs, Toolpath path)
    {
        double unit = path.InchUnits ? 25.4 : 1;
        int decimals = path.InchUnits ? 4 : 3;
        if (Turns.IsMatch(code))
            return "it may have more than one turn";
        string? text = null;
        foreach (var arc in arcs)
        {
            double sweep = Math.Abs(ArcMath.Sweep(arc)) * 180 / Math.PI;
            if (sweep > 360 - NearHalf)
                return "a full circle has no form with R";
            if (Math.Abs(sweep - 180) < NearHalf)
                return "it is about half a circle, and with R its centre would not be exact";
            var (start, end) = ArcMath.Radii(arc);
            string word = "R" + (sweep > 180 ? "-" : "") + ProgramEdit.Number((start + end) / 2 / unit, decimals);
            if (text is not null && text != word)
                return "it runs more than once, with another radius each time";
            text = word;
        }
        // R in place of the first word; the others go, with the space before them.
        var words = Centre.Matches(code);
        for (int k = words.Count - 1; k >= 0; k--)
        {
            var word = words[k];
            int at = word.Index, end = word.Index + word.Length;
            if (k == 0)
            {
                line = line[..at] + text + line[end..];
                break;
            }
            while (at > 0 && line[at - 1] == ' ')
                at--;
            line = line[..at] + line[end..];
        }
        return null;
    }
}
