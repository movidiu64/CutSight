using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.GCode;

// Fanuc and Haas: codes that mean the same as another one, and codes of one block besides the moves and cycles:
// G27 and G29 of the reference point, G31, the tool offsets G45–G48, codes whose words are not a move.
public sealed partial class Interpreter
{
    /// <summary>Fanuc, Haas or a program that shows neither: not Heidenhain, Philips, LinuxCNC or a wire machine.</summary>
    private bool FanucOrHaas(State s) => !s.IsWire && !_dialect.HeidenhainCycles && !_dialect.PhilipsCycles && !_dialect.LinuxCnc;

    /// <summary>Codes with the meaning of another one get its number, so that nothing further on can forget them.</summary>
    private void SameCodes(List<int> gCodes, List<int> mCodes, State s)
    {
        if (!FanucOrHaas(s))
            return;
        bool lathe = s.Lathe is not null, haas = _dialect.HaasRules != false, fanuc = _dialect.HaasRules != true;
        for (int i = 0; i < mCodes.Count && !gCodes.Exists(g => g is 650 or 660); i++) // M is an argument of the macro there
        {
            mCodes[i] = mCodes[i] switch
            {
                16 when haas && !lathe => 6,
                199 when haas && !lathe => 30,
                299 when haas && lathe => 30,
                321 when haas && lathe => 21,
                322 when haas && lathe => 22,
                198 when fanuc => 98,
                var m => m,
            };
        }
        if (!fanuc)
            return;
        for (int i = 0; i < gCodes.Count; i++)
        {
            gCodes[i] = gCodes[i] switch
            {
                282 => 280,
                301 or 302 => 300,
                842 => 840,
                843 when !lathe => 740,
                831 when lathe => 830,
                var g => g,
            };
        }
    }

    /// <summary>Codes of a mill whose block has no plain move, or a move of its own. True when the block's X, Y and Z are used up.</summary>
    private bool OneBlockCodes(List<int> gCodes, Dictionary<char, Word> words, bool hasAxes, int line, State s)
    {
        if (!FanucOrHaas(s))
            return false;
        if (gCodes.Contains(220) || gCodes.Contains(230))
        {
            if (gCodes.Contains(220))
                s.InfoOnce("g22", line, "G22 (limits of the travel): the box is not checked here.");
            return true;
        }
        if (gCodes.Contains(1070) && _dialect.HaasRules != false)
        {
            CylindricalMapping(words, line, s);
            return true;
        }
        if (gCodes.Contains(50) || gCodes.Contains(51))
            return true; // X0 Y0 Z0 only name the axes
        if (gCodes.Contains(270))
        {
            if (hasAxes)
                AddLinear(MoveKind.Rapid, Target(words, s), line, s);
            s.InfoOnce("g27", line, "G27 (reference point check): the rapid to its point is shown. The control stops with an alarm when that is not the reference point; where it is on the machine is not known here.");
            return true;
        }
        if (gCodes.Contains(290))
        {
            if (hasAxes)
                FromReferencePoint(words, line, s);
            return true;
        }
        if (gCodes.Contains(310) || gCodes.Contains(318))
        {
            CheckSkip(words, line, s);
            if (hasAxes)
            {
                RequireFeed(line, s);
                var target = Target(words, s);
                if (!target.ApproximatelyEquals(s.Position))
                    s.AddProbing(target, line);
                s.Position = target;
            }
            s.SkipLine = line;
            return true;
        }
        return false;
    }

    /// <summary>
    /// G31: what the control asks of its block. Haas mill NGC 2025, p. 338: a feed in the same block, and no cutter compensation. Fanuc
    /// B-64604EN/01, 4.6: alarm PS0035 with tool radius or nose radius compensation on.
    /// </summary>
    private void CheckSkip(Dictionary<char, Word> words, int line, State s)
    {
        s.WarnOnce("g31", line, "G31 (skip): the move is drawn to its programmed end, without cutting; where the signal stops it is not known.");
        if (_dialect.HaasRules == true && !words.ContainsKey('F') && s.Feed > 0)
            s.WarnOnce("g31-feed", line, "G31 without F in its block: Haas asks for the feed in the same block. The F in force is used.");
        if (s.Compensation == CutterCompensation.Off)
            return;
        if (_dialect.HaasRules == true)
            s.WarnOnce("g31-offset", line, "G31 with G41 / G42 on: Haas says not to use cutter compensation with it. Write G40 before it.");
        else
            s.Error(line, "G31 with G41 / G42 on: the control stops (alarm PS0035). Write G40 before it.");
    }

    /// <summary>
    /// G29 (Fanuc common manual p. 94, Haas mill p. 324): the axes of the block go to the point given in the last G28 or G30, and
    /// from there to the programmed one. With G91 the distances count from the point of the G28.
    /// </summary>
    private void FromReferencePoint(Dictionary<char, Word> words, int line, State s)
    {
        if (s.ReferenceVia is not { } via)
        {
            s.WarnOnce("g29", line, "G29 without a G28 before it: there is no point to go through, so it is drawn straight to its own point.");
            AddLinear(MoveKind.Rapid, Target(words, s), line, s);
            return;
        }
        var p = s.Position;
        var through = new Vec3(words.ContainsKey('X') ? via.X : p.X, words.ContainsKey('Y') ? via.Y : p.Y, words.ContainsKey('Z') ? via.Z : p.Z);
        AddLinear(MoveKind.Rapid, through, line, s);
        AddLinear(MoveKind.Rapid, Target(words, s), line, s);
    }

    /// <summary>
    /// G45–G48 (Fanuc mill manual p. 143): each axis of the block goes further (G45) or less far (G46) by the offset D, or by twice
    /// of it (G47, G48). A distance of 0 goes by the offset in G91, with the sign written before the 0, and nowhere in G90.
    /// </summary>
    private Vec3 LongerOrShorter(int code, Vec3 target, Dictionary<char, Word> words, int line, State s)
    {
        if (s.Compensation != CutterCompensation.Off)
        {
            s.Error(line, $"{FormatG(code)} while cutter compensation (G41 / G42) is on: the control does not allow both. The offset is left out.");
            return target;
        }
        double by = s.RadiusOf(line) * (code is 450 or 460 ? 1 : 2) * (code is 450 or 470 ? 1 : -1);
        double Axis(char letter, double from, double to)
        {
            if (!words.TryGetValue(letter, out var word))
                return to;
            double way = to - from;
            if (Math.Abs(way) > 1e-9)
                return to + Math.Sign(way) * by;
            return s.Absolute ? to : to + (double.IsNegative(word.Value) ? -by : by);
        }
        var p = s.Position;
        return new Vec3(Axis('X', p.X, target.X), Axis('Y', p.Y, target.Y), Axis('Z', p.Z, target.Z));
    }

    /// <summary>I, J, K or R in a straight move: nearly always an arc whose G02 / G03 is missing, so the path would be another one.</summary>
    private void WordsOfAnArc(Dictionary<char, Word> words, bool endsOffset, int line, State s)
    {
        if (!FanucOrHaas(s) || s.Compensation != CutterCompensation.Off || s.HasTilted)
            return; // with G40 – G42 they can be the direction of the offset
        if (endsOffset && string.Join(", ", "IJK".Where(words.ContainsKey)) is { Length: > 0 } vector)
        {
            s.WarnOnce("g40-vector", line, $"G40 with {vector}: that is the direction in which the tool leaves the contour (Fanuc B-64604EN-2). It is not simulated: the tool is drawn leaving from the end of the last offset move.");
            return;
        }
        string given = string.Join(", ", "IJKR".Where(words.ContainsKey));
        if (given.Length > 0)
            s.Warning(line, $"{given} in a straight move (G00 / G01) has no meaning: it is left out. Is a G02 or G03 missing, or the comma of ',R'?");
    }
}
