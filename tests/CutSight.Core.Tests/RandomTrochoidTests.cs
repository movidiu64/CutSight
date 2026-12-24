using System.Globalization;
using static CutSight.Core.Tests.RandomParts;

namespace CutSight.Core.Tests;

/// <summary>Trochoidal slots (Heidenhain cycle 275) along centre lines made up at random: what is cut is all that is within half the width of the line.</summary>
public partial class RandomProgramTests
{
    private const int TrochoidalSlots = 20;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Trochoidal_slot_is_as_wide_as_the_drawing(bool klartext)
    {
        for (int number = 0; number < TrochoidalSlots; number++)
        {
            var random = new Random(number * 193 + 5);
            double Number(double from, double to) => Math.Round(from + random.NextDouble() * (to - from), 3);
            double tool = Number(2, 5), side = Number(0.1, 0.6), wide = Math.Round(2 * (tool + side + tool * Number(0.3, 0.95)), 3), depth = Number(3, 14);
            // Lines and arcs that go on from each other without a corner.
            var line = new List<Side>();
            double heading = Number(0, 6.28);
            var at = new P2(Number(-15, 15), Number(-15, 15));
            int count = random.Next(1, 5);
            bool arc = random.Next(2) == 0;
            for (int i = 0; i < count; i++, arc = !arc)
            {
                var way = new P2(Math.Cos(heading), Math.Sin(heading));
                if (!arc)
                {
                    var to = at + way * Number(6, 20);
                    line.Add(new Side(at, to, null, false));
                    at = to;
                    continue;
                }
                bool left = random.Next(2) == 0;
                double radius = wide / 2 + Number(2, 10), sweep = Number(0.4, 1.4) * (left ? 1 : -1);
                var center = at + new P2(-way.Y, way.X) * (left ? radius : -radius);
                heading += sweep;
                var end = center + new P2(Math.Sin(heading), -Math.Cos(heading)) * (left ? radius : -radius);
                line.Add(new Side(at, end, center, left));
                at = end;
            }

            string F(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
            string To(P2 p) => F($"X{p.X:+0.00000;-0.00000;+0} Y{p.Y:+0.00000;-0.00000;+0}");
            double infeed = Number(1.5, 6);
            string q = F($"Q215=+0 Q219=+{wide} Q368=+{side} Q436=+{Number(0.5, 1.8)} Q207=800 Q351={(random.Next(2) == 0 ? "+1" : "-1")} Q201=-{depth} Q202=+{infeed} Q206=150 Q338=+0 Q385=300 Q369=+{(random.Next(2) == 0 ? 0 : 0.2)} Q200=2 Q203=+0 Q204=50 Q366={(random.Next(2) == 0 ? 0 : 2)}");
            string program = klartext
                ? string.Join("\n", ["BEGIN PGM SLOT MM", F($"TOOL DEF 1 L+0 R+{tool}"), "TOOL CALL 1 Z S5000", "L Z+100 R0 FMAX M3", "CYCL DEF 14.0 CONTOUR", "CYCL DEF 14.1 CONTOUR LABEL 1",
                    $"CYCL DEF 275 TROCHOIDAL SLOT {q}", "CYCL CALL", "L Z+100 R0 FMAX M30", "LBL 1", $"L {To(line[0].From)} R0",
                    .. line.SelectMany(s => s.Center is { } c ? (string[])[$"CC {To(c)}", $"C {To(s.To)} DR{(s.Ccw ? "+" : "-")}"] : [$"L {To(s.To)}"]), "LBL 0", "END PGM SLOT MM"])
                : string.Join("\n", ["%SLOT G71 *", F($"G99 T1 L+0 R+{tool} *"), "T1 G17 S5000 *", "G00 G40 G90 Z+100 M3 *", "G37 P01 1 *", $"G275 {q} *", "G79 *", "G00 Z+100 M30 *", "G98 L1 *",
                    $"G01 {To(line[0].From)} *", .. line.Select(s => s.Center is { } c ? $"I{F($"{c.X:+0.00000;-0.00000;+0}")} J{F($"{c.Y:+0.00000;-0.00000;+0}")} {(s.Ccw ? "G03" : "G02")} {To(s.To)} *" : $"G01 {To(s.To)} *"),
                    "G98 L0 *", "N99999999 %SLOT G71 *"]);
            var path = Run(program, "heidenhain-iso");
            string? wrong = WrongMessage(path) ?? Wrong(path, depth, infeed, tool, p => line.Min(s => Distance(p, s)) - wide / 2, _ => true);
            Assert.True(wrong is null, $"Part {number}, heidenhain-iso: {wrong}\n\n{program}");
        }
    }
}
