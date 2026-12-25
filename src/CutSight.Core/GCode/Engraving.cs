using System.Globalization;
using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.GCode;

/// <summary>Haas G47, a line of text engraved by one block (mill manual 2025, p. 347–353).</summary>
public sealed partial class Interpreter
{
    /// <summary>The macro variable with the next serial number.</summary>
    private const int SerialNumber = 599;

    /// <summary>
    /// G47 P0 (TEXT), P1 (serial number), P2 (date and time) or P32–P126 (one character): from X Y, at the angle I, letters of
    /// the height J, down to Z at the feed E, back to R between the strokes. The manual does not show the control's letters,
    /// so plain ones stand for them.
    /// </summary>
    private static void Engrave(string? comment, Dictionary<char, Word> words, Func<Word, double> length, int line, State s)
    {
        if (s.Plane != Plane.XY)
        {
            s.Error(line, "G47 (engraving) works in the G17 (XY) plane only; the text is left out.");
            return;
        }
        int kind = words.TryGetValue('P', out var p) ? (int)Math.Round(p.Value) : 0;
        string text = comment?.Trim() ?? "";
        switch (kind)
        {
            case 0:
                break;
            case 1 when !text.Contains('#'):
                if (int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int next))
                    s.SetKeptVariable(SerialNumber, next);
                s.InfoOnce("g47-set", line, "G47 P1 without # only sets the next serial number (#599): nothing is engraved.");
                return;
            case 1:
            {
                int digits = text.Count(c => c == '#');
                double number = s.KeptVariable(SerialNumber) ?? 1;
                s.InfoOnce("g47-serial", line, $"G47 P1: the serial number is in the control (#599); {number:0} is drawn.");
                string shown = number.ToString("0", CultureInfo.InvariantCulture).PadLeft(digits, '0');
                int at = shown.Length - digits;
                text = string.Concat(text.Select(c => c == '#' ? shown[at++] : c));
                s.SetKeptVariable(SerialNumber, number + 1);
                break;
            }
            case 2:
                text = "00/00/0000 00:00:00";
                s.InfoOnce("g47-date", line, "G47 P2 (date and time of the engraving): zeros are drawn in its place.");
                break;
            case >= 32 and <= 126:
                text = ((char)kind).ToString();
                break;
            default:
                s.Error(line, $"G47 P{kind}: P is 0 (text), 1 (serial number), 2 (date and time) or 32 to 126 (a character); the text is left out.");
                return;
        }
        if (text.Length == 0)
        {
            s.Error(line, "G47 P0 without a text in brackets in its block: nothing is engraved.");
            return;
        }
        if (!words.TryGetValue('Z', out var zWord))
        {
            s.Error(line, "G47 without Z, the depth: the text is left out.");
            return;
        }
        if (!s.Absolute)
            s.Warning(line, "G47 with G91: what is incremental then depends on the settings of the control; its X, Y, Z and R are read as absolute here.");
        if (s.Compensation != CutterCompensation.Off)
            s.Warning(line, "G47 with G41 / G42 on: the text is cut along the middle of its lines; cancel the compensation with G40 before it.");

        double height = words.TryGetValue('J', out var j) ? length(j) : s.Inch ? 25.4 : 1;
        double angle = (words.TryGetValue('I', out var i) ? i.Value : 0) * Math.PI / 180;
        var start = new Vec3(words.TryGetValue('X', out var x) ? length(x) : s.Position.X, words.TryGetValue('Y', out var y) ? length(y) : s.Position.Y, 0);
        double depth = length(zWord), back = words.TryGetValue('R', out var r) ? length(r) : s.Position.Z;
        double feed = s.Feed, plunge = words.TryGetValue('E', out var e) ? length(e) : feed;
        if (height <= 0)
        {
            s.Error(line, "G47: J, the height of the letters, has to be more than 0; the text is left out.");
            return;
        }
        if (back <= depth)
        {
            s.Error(line, "G47: the return plane R is not above the depth Z; the text is left out.");
            return;
        }
        RequireFeed(line, s);
        s.InfoOnce("g47", line, "G47 (engraving): the letters of the control are not known here. Plain ones of the same height stand for them; the depth, the place, the angle and the way between the strokes are the programmed ones, the width of the text is not exact.");

        var compensation = s.Compensation;
        s.Compensation = CutterCompensation.Off;
        double unit = height / SingleLineText.CapHeight;
        var (sin, cos) = Math.SinCos(angle);
        Vec3 At((double X, double Y) q, double z) => new(start.X + unit * (q.X * cos - q.Y * sin), start.Y + unit * (q.X * sin + q.Y * cos), z);
        AddLinear(MoveKind.Rapid, start with { Z = s.Position.Z }, line, s);
        AddLinear(MoveKind.Rapid, start with { Z = back }, line, s);
        var strokes = SingleLineText.Strokes(text, out string left);
        foreach (var stroke in strokes)
        {
            AddLinear(MoveKind.Rapid, At(stroke[0], back), line, s);
            s.Feed = plunge;
            AddLinear(MoveKind.Linear, At(stroke[0], depth), line, s);
            s.Feed = feed;
            foreach (var point in stroke.Skip(1))
                AddLinear(MoveKind.Linear, At(point, depth), line, s);
            AddLinear(MoveKind.Rapid, At(stroke[^1], back), line, s);
        }
        s.Compensation = compensation;
        if (left.Length > 0)
            s.Warning(line, $"G47 does not have the character \"{left[0]}\": it is left out of the text.");
    }
}
