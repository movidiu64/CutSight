using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;
using CutSight.Core.Wire;

namespace CutSight.Core.Tests;

/// <summary>How far the wire leans against what the machine takes: the guides, the travel of U / V, the largest angle.</summary>
public class WireLimitTests
{
    // A 20 × 20 opening, 20 mm thick, 5° on each side; the size is held on top.
    private static readonly string[] Die =
    [
        "H000 = +000000.100000;", "TP 20.;", "TN 0.;", "G92 X0 Y0;", "G41 H000;", "G51 A0.;", "G01 X10.;", "A5.;",
        "Y10.;", "X-10.;", "Y-10.;", "X10.;", "Y0.;", "G50 A0.;", "G40 H000;", "G01 X0.;", "M02;",
    ];

    private static readonly double Slope = Math.Tan(5 * Math.PI / 180);

    private static Toolpath Run(WireMachine machine, params string[] lines) =>
        Interpreter.Run(string.Join("\n", lines), new InterpreterOptions { WireMachine = machine });

    private static List<Diagnostic> Warnings(Toolpath path) => path.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Warning).ToList();

    [Fact]
    public void The_travel_comes_from_the_distance_between_the_guides()
    {
        var path = Run(new WireMachine(100, 30), Die);
        var lean = WireLean.Find(path)!;
        Assert.Equal((130.0, false), (lean.Span, lean.Estimated));
        Assert.Equal(5, lean.Angle.Value, 6); // outside, it swings round the corners
        Assert.Equal(130 * Slope, lean.U.Value, 6);
        Assert.Equal(130 * Slope, lean.V.Value, 6);
        Assert.Empty(Warnings(path));
    }

    [Fact]
    public void Without_the_guides_it_is_estimated_from_the_part()
    {
        var lean = WireLean.Find(Run(new WireMachine(), Die))!;
        Assert.True(lean.Estimated);
        Assert.Equal((20 + 20.32) * Slope, lean.U.Value, 6);

        var over = Assert.Single(Warnings(Run(new WireMachine(Travel: 3), Die)), w => w.Message.StartsWith("U "));
        Assert.Contains("Estimated", over.Message);
        Assert.Empty(Warnings(Run(new WireMachine(Travel: 4), Die)));
    }

    [Fact]
    public void Too_much_travel_or_angle_is_a_warning_on_its_line()
    {
        var path = Run(new WireMachine(100, 30, Travel: 11), Die);
        var warnings = Warnings(path);
        Assert.Equal(2, warnings.Count);
        Assert.All(warnings, w => Assert.Contains("11 mm it travels", w.Message));
        Assert.All(warnings, w => Assert.InRange(w.Line, 7, 13));
        Assert.Empty(Warnings(Run(new WireMachine(100, 30, Travel: 11.4), Die)));

        // Leaning inwards, the wire stands in the corner of both faces: more than on the sides.
        string[] inwards = Die.Select(l => l == "G51 A0.;" ? "G52 A0.;" : l).ToArray();
        var angle = Assert.Single(Warnings(Run(new WireMachine(MaxAngle: 6), inwards)));
        Assert.Contains("7.05°", angle.Message);
        Assert.Empty(Warnings(Run(new WireMachine(MaxAngle: 5), Die)));
        Assert.Empty(Warnings(Run(new WireMachine(MaxAngle: 7.1), inwards)));
    }

    [Fact]
    public void The_upper_guide_stands_above_the_part()
    {
        var low = Assert.Single(Warnings(Run(new WireMachine(15, 30), Die)));
        Assert.Contains("15 mm above the table", low.Message);
        Assert.Contains("20 mm", low.Message);
    }

    [Fact]
    public void An_upright_wire_and_a_mill_have_no_lean()
    {
        string[] upright = Die.Where(l => l != "A5.;").ToArray();
        var path = Run(new WireMachine(100, 30, 0.1, 0.1), upright);
        Assert.Null(WireLean.Find(path));
        Assert.Empty(Warnings(path));
        Assert.Null(WireLean.Find(Run(new WireMachine(100, 30, 1, 1), "G21 G90 G0 X0 Y0 Z5", "G1 Z-2 F100", "X40")));
    }

    [Fact]
    public void The_wire_goes_through_both_guides()
    {
        var path = Run(new WireMachine(100, 30), Die);
        // The program plane is at 20 above the table, the other face on the table, 1 mm to the right.
        var (lower, upper) = WireLean.Guides(path, new Vec3(5, 5, 20), new Vec3(6, 5, 0))!.Value;
        Assert.Equal((5 + 50 / 20.0, -30.0), (lower.X, lower.Z));
        Assert.Equal((5 - 80 / 20.0, 100.0), (upper.X, upper.Z));
        Assert.Equal((5.0, 5.0), (lower.Y, upper.Y));
        Assert.Null(WireLean.Guides(Run(new WireMachine(100), Die), default, default));
    }

    [Fact]
    public void A_comment_sets_the_machine_for_one_program()
    {
        var path = Run(new WireMachine(200, 50, 60, 30), ["(CUTSIGHT GUIDES U100 L30 T11)", .. Die]);
        Assert.Equal(new WireMachine(100, 30, 11, 30), path.WireMachine);
        Assert.Equal(2, Warnings(path).Count);

        foreach (string wrong in new[] { "GUIDES", "GUIDES U0", "GUIDES A95", "GUIDES U100 U120", "GUIDES X5" })
            Assert.Contains("the guides take U", Assert.Single(Warnings(Run(new WireMachine(), [$"(CUTSIGHT {wrong})", .. Die]))).Message);
    }

    [Fact]
    public void The_angle_of_the_comment_stays_in_degrees_in_an_inch_program()
    {
        var path = Run(new WireMachine(), "(CUTSIGHT GUIDES U4 L1 T1.5 A20)", "G20;", "H000 = +000000.004;", "TP 1.;", "TN 0.;", "G92 X0 Y0;", "T91;", "G01 X1.;", "M02;");
        Assert.Equal(101.6, path.WireMachine.UpperGuide!.Value, 6);
        Assert.Equal(20, path.WireMachine.MaxAngle!.Value, 9);
    }
}
