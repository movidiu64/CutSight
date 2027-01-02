using System.Globalization;
using System.Text.RegularExpressions;
using CutSight.Core.Geometry;

namespace CutSight.Core.GCode;

/// <summary>
/// Fanuc wire EDM (ROBOCUT and the older tape-cut controls): D picks the offset register and S the cutting
/// condition of the pass, M60 / M50 thread and cut the wire, G92 X Y I J sets the start and the part's planes,
/// G51 / G52 T the taper, U / V the wire's distance from upright on the auxiliary plane.
/// </summary>
public sealed partial class Interpreter
{
    private static readonly Regex OriginPlaneWord = new(@"(?<![A-Z])([IJ])\s*([+-]?(?:\d+\.?\d*|\.\d+))", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// The part's planes from the first G92 with I: J is the program plane's height above the part's lower face,
    /// I the way from it to the auxiliary plane, the other face of the part (negative: below).
    /// </summary>
    private WireSetup FanucWireSetup(string[] lines, bool inch)
    {
        double program = 0;
        double? other = null;
        var units = UnitByLine(lines, inch);
        for (int i = 0; i < lines.Length; i++)
        {
            string code = Regex.Replace(lines[i], @"\([^)]*\)?|;.*", " ");
            if (!Dialect.OriginBlock.IsMatch(code))
                continue;
            var planes = OriginPlaneWord.Matches(code).GroupBy(m => char.ToUpperInvariant(m.Groups[1].Value[0]))
                .ToDictionary(g => g.Key, g => double.Parse(g.First().Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture) * units[i]);
            if (!planes.TryGetValue('I', out double toOther) || !double.IsFinite(toOther) || Math.Abs(toOther) < 1e-9)
                continue;
            program = planes.GetValueOrDefault('J');
            other = program + toOther;
            break;
        }
        return new WireSetup(new Dictionary<int, WireOffset>(), [], program, other);
    }

    /// <summary>The Fanuc wire codes that mean something else on a mill, taken out of the block.</summary>
    /// <returns>True when U / V move the wire's other end.</returns>
    private bool FanucWireCodes(List<int> gCodes, List<int> mCodes, Dictionary<char, Word> words, int line, State s)
    {
        bool Take(int code) => gCodes.Remove(code);
        s.CentreDeviation = null;
        s.ActiveD ??= 0; // without a D, register 0
        if (mCodes.Remove(60))
            s.WireThreaded = true;
        if (mCodes.Remove(50))
            s.CutWire();
        // The others switch machine functions: tank, flushing, conditions, corner control, the taper mode (M15).
        mCodes.RemoveAll(m => m is not (0 or 1 or 2 or 30 or 98 or 99));
        if (mCodes.Contains(98) || gCodes.Any(g => g is 650 or 660))
            return false; // the words are the call's arguments

        if (words.TryGetValue('D', out var d) && !gCodes.Contains(100))
            s.Tool = Math.Max(0, (int)Math.Round(d.Value)); // each register is a pass
        foreach (char letter in "SHBWECAZ")
            words.Remove(letter); // cutting conditions and settings of M codes

        if (Take(100))
        {
            if (words.TryGetValue('P', out var p) && words.Remove('R', out var value))
            {
                // G10 P1 R0.144: the offset of D1.
                int number = (int)Math.Round(p.Value);
                s.RegisterOverrides[number] = s.Absolute ? Length(value, s) : s.RegisterOverrides.GetValueOrDefault(number) + Length(value, s);
            }
            else
            {
                s.WarnOnce("fanuc-wire-g10", line, "G10 without P and R (an offset register and its value) is not simulated: it gives the control data, such as cutting conditions in X and Y, and does not move the wire.");
            }
            // All words of the block are data: none of them is a place for the G01 in force.
            foreach (char letter in "XYIJKLRUVPQTDF")
                words.Remove(letter);
        }
        Take(110);

        // Taper: G51 left / G52 right with the angle T, kept until another T or G50.
        if (Take(500))
            s.TaperSide = 0;
        if (Take(510))
            s.TaperSide = 1;
        if (Take(520))
            s.TaperSide = -1;
        if (words.Remove('T', out var t))
            s.TaperValue = Angle(t);
        s.TaperAngle = s.TaperSide * s.TaperValue;
        if (s.TaperAngle != 0)
        {
            if (s.Wire is { Thickness: not null })
                s.InfoOnce("taper", line, "Taper (G51 / G52 with T): the size is held on the program plane (J of G92); the contour on the auxiliary plane, I from it, is drawn beside it. G51 is read as leaning left of the travel, G52 as right.");
            else
                s.WarnOnce("taper", line, "Taper (G51 / G52 with T) without I in the G92 block (the distance to the other face of the part): only the program plane is shown.");
        }

        if (gCodes.Contains(920))
        {
            if (words.Remove('I', out var toOther) && Math.Abs(Length(toOther, s)) > 1e-9)
            {
                double distance = Length(toOther, s), height = words.TryGetValue('J', out var j) ? Length(j, s) : 0;
                s.SecondaryPlane = distance;
                if (s.Wire is { TableToProgram: double tp, TableToNext: double tn } && (Math.Abs(tp - height) > 1e-6 || Math.Abs(tn - tp - distance) > 1e-6))
                    s.WarnOnce("fanuc-wire-planes", line, "This G92 gives other planes (I, J) than the first one: the whole program is shown between the first planes.");
            }
            words.Remove('J');
            words.Remove('K');
            s.SecondaryOffset = new Vec3(
                words.Remove('U', out var u0) ? Length(u0, s) : s.SecondaryOffset.X,
                words.Remove('V', out var v0) ? Length(v0, s) : s.SecondaryOffset.Y, 0);
            return false;
        }

        foreach (int code in gCodes.Where(g => g is >= 700 and < 900).ToList())
        {
            // Positioning by touch (edges, corners, hole centres): not the drilling cycles of a mill.
            Take(code);
            s.WarnOnce($"fanuc-wire-g{code}", line, $"{FormatG(code)} is not simulated on a Fanuc wire machine: its positions are found on the machine. The block is left out.");
            words.Clear();
        }

        bool u = words.Remove('U', out var uw), v = words.Remove('V', out var vw);
        if (!u && !v)
            return false;
        double du = u ? Length(uw, s) : s.SecondaryOffset.X, dv = v ? Length(vw, s) : s.SecondaryOffset.Y;
        if (s.TaperAngle != 0)
        {
            if (du == 0 && dv == 0 && s.SecondaryOffset != Vec3.Zero)
            {
                s.SecondaryOffset = Vec3.Zero; // U0 V0: upright again, and from there on the angle leans the wire
                return true;
            }
            if ((du != 0 || dv != 0) && s.SecondaryOffset == Vec3.Zero)
                s.WarnOnce("fanuc-wire-uv-taper", line, "U / V with a taper angle (G51 / G52 T): the angle gives the lean, U / V are left out.");
            return false;
        }
        if (s.Wire is not { Thickness: not null } wire)
        {
            if (du != 0 || dv != 0)
                s.WarnOnce("fanuc-wire-uv", line, "U / V without I in the G92 block (the distance to the auxiliary plane): the other face is not known, so only the program plane is shown.");
            return false;
        }
        s.SecondaryPlane ??= wire.TableToNext - wire.TableToProgram;
        if (!s.Absolute)
            s.InfoOnce("fanuc-wire-uv-g91", line, "U / V in G91: read as the whole distance between the two planes' points, not as an increment.");
        if ((s.Motion is MotionCw or MotionCcw || gCodes.Any(g => g is 20 or 30)) && (words.ContainsKey('K') || words.ContainsKey('L')))
        {
            s.CentreDeviation = new Vec3(words.Remove('K', out var k) ? Length(k, s) : 0, words.Remove('L', out var l) ? Length(l, s) : 0, 0);
        }
        s.SecondaryOffset = new Vec3(du, dv, 0);
        return true;
    }

    private sealed partial class State
    {
        /// <summary>Fanuc wire: T, the taper angle that G51 / G52 lean the wire by (degrees).</summary>
        public double TaperValue { get; set; }

        /// <summary>Fanuc wire: K / L of an arc, how far its centre on the auxiliary plane is from the one on the program plane.</summary>
        public Vec3? CentreDeviation { get; set; }

        /// <summary>
        /// The centre of an arc on the other face, from <paramref name="from"/> to <paramref name="to"/>: with K / L where
        /// they put it, otherwise about the same axis or moved with the wire, whichever fits. Null when none does.
        /// </summary>
        private Vec3? CentreOnOtherFace(Vec3 centre, Vec3 from, Vec3 to)
        {
            bool Fits(Vec3 c) => Math.Abs(Distance(c, from) - Distance(c, to)) < 0.01;
            if (CentreDeviation is { } off)
            {
                var given = new Vec3(centre.X + FaceRatio * off.X, centre.Y + FaceRatio * off.Y, centre.Z);
                return Fits(given) ? given : null;
            }
            return Fits(centre + Lean) ? centre + Lean : Fits(centre) ? centre : null;
        }
    }
}
