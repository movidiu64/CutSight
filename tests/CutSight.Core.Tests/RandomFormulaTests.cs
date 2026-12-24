using System.Globalization;
using CutSight.Core.GCode;
using static CutSight.Core.Tests.RandomParts;

namespace CutSight.Core.Tests;

/// <summary>Heidenhain contours by formula at random: circles and rectangles in files of their own, put together with | &amp; \ and ^, cut into the stock.</summary>
public partial class RandomProgramTests
{
    private const int ContourFormulas = 10;

    [Fact]
    public void Contour_formula_cuts_what_it_says()
    {
        int cut = 0;
        for (int number = 0; number < ContourFormulas; number++)
        {
            var random = new Random(number * 61 + 9);
            double Number(double from, double to) => Math.Round(from + random.NextDouble() * (to - from), 3);
            string F(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
            var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var inside = new List<Func<P2, bool>>();
            var edge = new List<P2>();
            var model = new List<string> { "BEGIN PGM MODEL MM" };
            int count = random.Next(2, 5);
            for (int k = 1; k <= count; k++)
            {
                var middle = new P2(Number(-28, 28), Number(-28, 28));
                if (random.Next(2) == 0)
                {
                    double r = Number(9, 24);
                    files[$"C{k}"] = F($"BEGIN PGM C{k} MM\nCC X{middle.X:+0.###;-0.###} Y{middle.Y:+0.###;-0.###}\nLP PR+{r} PA+0\nCP IPA+360 DR+\nEND PGM C{k} MM");
                    inside.Add(p => (p - middle).Length < r);
                    edge.AddRange(Enumerable.Range(0, 2000).Select(i => middle + new P2(Math.Cos(i * Math.PI / 1000), Math.Sin(i * Math.PI / 1000)) * r));
                }
                else
                {
                    double a = Number(9, 22), b = Number(9, 22);
                    files[$"C{k}"] = F($"BEGIN PGM C{k} MM\nL X{middle.X - a:+0.###;-0.###} Y{middle.Y - b:+0.###;-0.###} R0 FMAX\nL X{middle.X + a:+0.###;-0.###}\nL Y{middle.Y + b:+0.###;-0.###}\nL X{middle.X - a:+0.###;-0.###}\nL Y{middle.Y - b:+0.###;-0.###}\nEND PGM C{k} MM");
                    inside.Add(p => Math.Abs(p.X - middle.X) < a && Math.Abs(p.Y - middle.Y) < b);
                    for (int i = 0; i < 500; i++)
                    {
                        double t = i / 250.0 - 1;
                        edge.AddRange([middle + new P2(t * a, -b), middle + new P2(t * a, b), middle + new P2(-a, t * b), middle + new P2(a, t * b)]);
                    }
                }
                model.Add($"DECLARE CONTOUR QC{k} = \"C{k}\"");
            }
            // ((1 op 2) op 3) op 4
            string formula = "QC1";
            var is_ = inside[0];
            for (int k = 2; k <= count; k++)
            {
                char op = "||\\&^"[random.Next(5)];
                var (left, right) = (is_, inside[k - 1]);
                formula = $"({formula} {op} QC{k})";
                is_ = op switch { '|' => p => left(p) || right(p), '&' => p => left(p) && right(p), '\\' => p => left(p) && !right(p), _ => p => left(p) != right(p) };
            }
            model.AddRange([$"QC10 = {formula}", "END PGM MODEL MM"]);
            files["MODEL"] = string.Join("\n", model);
            // The edge of the result: points of the outlines with something else on the other side.
            var wall = edge.Where(p => Enumerable.Range(0, 8).Select(i => is_(p + new P2(Math.Cos(i * Math.PI / 4 + 0.1), Math.Sin(i * Math.PI / 4 + 0.1)) * 0.01)).Distinct().Count() == 2).ToList();
            double Stays(P2 p) => (is_(p) ? -1 : 1) * wall.Min(q => (q - p).Length);
            double depth = Number(4, 12), infeed = Number(2, 6), tool = 2;
            bool climb = random.Next(2) == 0;
            // Cut only where the cutter goes in somewhere.
            bool room = Enumerable.Range(0, 60 * 60).Select(i => new P2(i % 60 * 2 - 59.3, i / 60 * 2 - 59.3)).Any(p => is_(p) && Stays(p) < -tool - 1);
            if (!room)
                continue;
            string program = string.Join("\n", "BEGIN PGM T MM", F($"TOOL DEF 1 L+0 R+{tool}"), "SEL CONTOUR \"MODEL\"",
                F($"CYCL DEF 20 CONTOUR DATA Q1=-{depth} Q2=+1 Q3=+0 Q4=+0 Q5=+0 Q6=+2 Q7=+50 Q8=+0 Q9={(climb ? "+1" : "-1")}"), "TOOL CALL 1 Z S5000", "L Z+100 R0 FMAX M3",
                F($"CYCL DEF 22 ROUGH-OUT Q10=-{infeed} Q11=150 Q12=500 Q18=0 Q19=0 Q208=5000"), "CYCL CALL", "L Z+100 R0 FMAX M30", "END PGM T MM");
            var path = Interpreter.Run(program, new InterpreterOptions { NamedSubprogramSource = name => files.TryGetValue(name, out string? text) ? (text, name + ".H") : null });
            string? wrong = WrongMessage(path) ?? Wrong(path, depth, infeed, tool, Stays, p => Stays(p) < -tool - 0.2);
            Assert.True(wrong is null, $"Part {number}, heidenhain-iso: {wrong}\n\n{program}\n\n{string.Join("\n\n", files.Values)}");
            cut++;
        }
        Assert.True(cut > ContourFormulas / 2, $"only {cut} of {ContourFormulas} have room for the cutter");
    }
}
