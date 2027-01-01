namespace CutSight.Core.GCode;

// Before a block is run: does the control have its codes, and are they simulated? (docs/controls, through ControlCodes)
public sealed partial class Interpreter
{
    private ControlCodes _codes = ControlCodes.For(Dialect.Generic, wire: false);

    /// <summary>
    /// Codes that are not simulated, but only change how the block's own X, Y and Z are reached, or what comes after it: their
    /// block still moves. The words of all others are values of theirs, or a path that a straight line would show wrong.
    /// </summary>
    private static readonly HashSet<int> BlockStillMoves =
    [
        380, 401, 411, 421, 412, 413, 414, 415, 416, 422, 424, 425, 426, 431, 433, 434, 435, 437, 441, 447, 449, 490, 491, 499,
        500, 502, 504, 505, 506, 514, 515, 516, 542, 804, 805, 932, 964, 1600,
        1410, 1430, 2340, 2540, 2550, 2690, 690, 691, 2500,
    ];

    /// <summary>Codes that are not simulated and say so in words of their own, further on.</summary>
    private bool SaysItself(int g) =>
        _dialect.HeidenhainCycles ? g is 390 or 430 or 440 or 530 or 550 or (>= 560 and <= 590) or (>= 740 and <= 780) or 840 or 860 || g is >= 2000 and < 3000 || IsContourCycle(g / 10)
        : _dialect.PhilipsCycles ? g == 740
        : g == 544 || (_dialect.Turning ? g is 360 or 370 or 371 or 372 or 1050 : g == 470 && _dialect.HaasRules != false);

    /// <summary>
    /// A code that the control does not have is never run with the meaning it has on another control: the block is left out, with
    /// an error. A code that it has and CutSight does not simulate is said, and so is an M code that no table has.
    /// </summary>
    /// <returns>True when the whole block is left out.</returns>
    private bool CheckCodes(List<int> gCodes, List<int> mCodes, Dictionary<char, Word> words, int line, State s)
    {
        bool klartext = _heidenhain?.Klartext is not null; // its G codes are not the program's
        bool stops = false;
        foreach (int g in s.IsWire || klartext || _dialect.LinuxCnc ? [] : gCodes.Distinct().ToList())
        {
            if (!_codes.Has('G', g))
            {
                if (!_codes.Complete)
                {
                    if (g == 901)
                        continue; // absolute arc centres: neither Fanuc nor Haas, but other controls and CAM programs have it
                    s.WarnOnce($"unknown-g{g}", line, $"Unknown G-code {FormatG(g)}: it is left out, the rest of its block is drawn.");
                    gCodes.Remove(g);
                    continue;
                }
                stops = true;
                if (!_dialect.Turning && _dialect.HaasRules == false && IsHaasOnly(g))
                    s.Error(line, $"{FormatG(g)} is a Haas code, not a Fanuc one: the control stops (PS0010 IMPROPER G-CODE). The block is left out.");
                else if (_dialect.HaasRules == false)
                    s.Error(line, $"{FormatG(g)} is not a code of this control ({_dialect.Name}): it stops (PS0010 IMPROPER G-CODE), unless the builder of the machine has made a macro for it. The block is left out.");
                else
                    s.Error(line, $"{FormatG(g)} is not a code of this control ({_dialect.Name}): it stops with an alarm. The block is left out.");
            }
            else if (!SaysItself(g) && _codes.NotSimulated('G', g) is { } what)
            {
                gCodes.RemoveAll(other => other == g);
                if (BlockStillMoves.Contains(g))
                {
                    s.WarnOnce($"not-g{g}", line, $"{FormatG(g)} is not simulated ({what}): the moves are drawn as if it were not there.");
                    continue;
                }
                s.WarnOnce($"not-g{g}", line, $"{FormatG(g)} is not simulated ({what}): its block is left out.");
                foreach (char letter in words.Keys.Where(k => k is not ('F' or 'S' or 'T' or 'H' or 'D')).ToList())
                    words.Remove(letter);
            }
        }
        if (stops)
            return true;

        bool argument = !_dialect.HeidenhainCycles && !_dialect.PhilipsCycles && gCodes.Exists(g => g is 650 or 660); // M is a number for the macro
        foreach (int m in argument || (s.Lathe is null && s.IsWire && _dialect.FanucWire) ? [] : mCodes)
        {
            if (!_codes.Has('M', m * 10))
            {
                if (_dialect.LinuxCnc)
                    s.Error(line, $"M{m} does not exist in LinuxCNC: it stops with an error; the code is left out.");
                else
                    s.InfoOnce($"unknown-m{m}", line, $"M{m} is not one of the codes known for this control: the builder of the machine gives it its meaning. What it does is not simulated.");
            }
            else if (_dialect.LinuxCnc)
            {
                if (m is >= 62 and <= 65 or 67 or 68)
                    s.InfoOnce("lcnc-outputs", line, $"M{m} (an output of the machine) is not simulated: what it switches is not known here.");
            }
            else if (!s.IsWire && _codes.NotSimulated('M', m * 10) is { } what
                && !(_dialect.HeidenhainCycles && m is 97 or 98))
            {
                s.WarnOnce($"not-m{m}", line, $"M{m} is not simulated ({what}).");
            }
        }
        return false;
    }
}
