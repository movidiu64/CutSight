using System.Globalization;
using CutSight.Core.Analysis;
using CutSight.Core.GCode;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>The program check on a wire contour: one that is cut a little past its start, and one that really crosses itself.</summary>
public class WireCrossingTests
{
    private static string N(double v) => Math.Round(v, 3).ToString("0.0##", CultureInfo.InvariantCulture);

    private static List<string> Crossings(string program)
    {
        var (dialect, machine) = ControlCatalog.All["sodick-wire"];
        program = program.Replace("; ", ";\n");
        var path = Interpreter.Run(program, new InterpreterOptions { Dialect = dialect, Machine = machine, WireDiameter = 0.25 });
        Assert.DoesNotContain(path.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        return [.. ProgramAnalyzer.Analyze(path, program.Split('\n')).Findings.Where(d => d.Message.Contains("crosses itself")).Select(d => d.Message)];
    }

    [Fact]
    public void A_circle_cut_a_little_past_its_start_does_not_cross_itself()
    {
        foreach (double r in new[] { 3, 10, 50.0 })
        {
            foreach (double overlap in new[] { 0.3, 0.5, 1, 2 })
            {
                foreach (bool whole in new[] { false, true })
                {
                    double a = overlap / r;
                    string circle = whole ? $"G03 X{N(r)} Y0 I{N(-r)} J0;" : $"G03 X{N(-r)} Y0 I{N(-r)} J0; X{N(r)} Y0 I{N(r)} J0;";
                    Assert.Empty(Crossings($"H001 = 0.2; G92 X0. Y0.; T91; G41 H001; G01 X{N(r)} Y0; {circle} G03 X{N(r * Math.Cos(a))} Y{N(r * Math.Sin(a))} I{N(-r)} J0; G40 G01 X0 Y0; M02;"));
                }
            }
        }
    }

    [Fact]
    public void A_turned_square_cut_a_little_past_its_start_does_not_cross_itself()
    {
        foreach (double overlap in new[] { 0.3, 0.5, 2 })
        {
            for (int angle = 0; angle < 90; angle += 7)
            {
                double c = Math.Cos(angle * Math.PI / 180), s = Math.Sin(angle * Math.PI / 180);
                string At(double x, double y) => $"X{N(x * c - y * s)} Y{N(x * s + y * c)};";
                Assert.Empty(Crossings($"H001 = 0.2; G92 X0. Y0.; T91; G41 H001; G01 {At(10, 0)} {At(10, 10)} {At(-10, 10)} {At(-10, -10)} {At(10, -10)} {At(10, 0)} {At(10, overlap)} G40 G01 X0 Y0; M02;"));
            }
        }
    }

    [Fact]
    public void A_way_in_and_out_on_a_tangent_arc_with_an_overlap_does_not_cross()
    {
        // In on an arc of R3 that meets the circle of R10 at (10, 0), out on another one 1 mm further.
        double a = 0.1;
        string leave = $"X{N(10 * Math.Cos(a))} Y{N(10 * Math.Sin(a))}";
        double cx = 7 * Math.Cos(a), cy = 7 * Math.Sin(a);
        Assert.Empty(Crossings($"H001 = 0.; G92 X0. Y0.; T91; G01 X7. Y-3.; G03 X10. Y0 I0 J3.; G03 X-10. Y0 I-10. J0; X10. Y0 I10. J0; {leave} I-10. J0; " +
            $"X{N(cx - 3 * Math.Sin(a))} Y{N(cy + 3 * Math.Cos(a))} I{N(-3 * Math.Cos(a))} J{N(-3 * Math.Sin(a))}; G01 X0 Y1.; M02;"));
    }

    [Theory]
    [InlineData("G01 X10.; X-10. Y10.; X10.; X-10. Y0")] // the two diagonals
    [InlineData("G01 X10. Y10.; X0; X10. Y0; X0.05 Y0.")] // at 45 degrees, and back to the start
    [InlineData("G01 X10.; G03 X10. Y10. I0 J5.; G01 X5.; Y-5.; X0")] // a line over the first one, at right angles
    [InlineData("G01 X20.; Y5.; X0 Y1.; X20. Y-1.")] // at 6 degrees
    [InlineData("G01 X10.; Y5.; X5.; Y-0.05; X0")] // just 0.05 past it
    public void A_contour_that_crosses_itself_is_told(string contour)
    {
        Assert.Single(Crossings($"H001 = 0.; G92 X0. Y0.; T91; {contour}; M02;"));
    }

    [Fact]
    public void Small_segments_of_a_curve_that_crosses_itself_are_told()
    {
        // A loop (an eight) in pieces of about 0.1 mm.
        var points = Enumerable.Range(1, 500).Select(k => 2 * Math.PI * k / 500 - Math.PI / 2 - 0.3).Select(t => $"X{N(10 * Math.Cos(t) + 10)} Y{N(5 * Math.Sin(2 * t))};");
        Assert.NotEmpty(Crossings("H001 = 0.; G92 X0. Y0.; T91; G01 " + string.Join(" ", points) + " M02;"));
    }
}
