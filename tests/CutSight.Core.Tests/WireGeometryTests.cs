using CutSight.Core.Export;
using CutSight.Core.GCode;
using CutSight.Core.Measure;
using CutSight.Core.Toolpaths;
using CutSight.Core.Wire;

namespace CutSight.Core.Tests;

public class WireGeometryTests
{
    private static Toolpath Run(params string[] lines) => Interpreter.Run(string.Join("\n", lines));

    private static readonly string[] Header =
    [
        "H000 = + 00000.00039 (Aprch.)                      ;",
        "H001 = + 00000.00863 ( 1ST )                      ;",
        "H002 = + 00000.00600 ( 2ND )                       ;",
        "TP 0.0;",
        "TN 10.0;",
    ];

    [Fact]
    public void Contours_start_holes_and_cut_length()
    {
        var tp = Run([.. Header, "G92 X0 Y0;", "T84;", "T91;", "G01 X10;", "Y10;", "X0;", "Y0;", "T90;",
            "G00 X50;", "T91;", "G01 X60;", "T90;", "M02;"]);
        var contours = WireGeometry.Contours(tp);
        Assert.Equal(2, contours.Count);
        Assert.Equal(40, contours[0].Length, 6);
        Assert.True(contours[0].Closed);
        Assert.Equal(0, contours[0].StartHole.X, 6);
        Assert.Equal(10, contours[1].Length, 6);
        Assert.False(contours[1].Closed);
        Assert.Equal(50, contours[1].StartHole.X, 6);
        Assert.Equal(50, WireGeometry.CutLength(tp), 6);
        Assert.Null(WireGeometry.OtherFace(tp)); // nothing tapered
    }

    // A 20 mm square, wire upright at the lower face (TP) and 1 mm per 10 mm outwards above it.
    private static string[] Square(string tp, string tn) =>
    [
        "H000 = +000000.100000;", $"TP {tp};", $"TN {tn};", "G92 X0 Y0;", "T91;", "G42 H000;", "G52 A0.;", "G01 X10.;",
        "A5.7105931375;", "Y10.;", "X-10.;", "Y-10.;", "X10.;", "Y0.;", "G50 A0.;", "G40 H000;", "G01 X0.;", "T90;",
        "G00 X50.;", "T91;", "G01 X60.;", "T90;", "M02;",
    ];

    [Fact]
    public void Upper_and_lower_profile_of_a_tapered_cut()
    {
        var tp = Run(Square("0.", "10."));
        var profiles = Assert.IsType<WireProfiles>(WireGeometry.Profiles(tp));
        Assert.False(profiles.ProgramIsUpper);
        Assert.Equal((10.0, 0.0), (profiles.Upper.Z, profiles.Lower.Z));
        Assert.Same(profiles.Lower, profiles.Program);
        Assert.Equal(WireGeometry.CutLength(tp), profiles.Lower.Length, 6);

        // The left side runs down 1 mm further out on the upper face, on the same line of the program.
        var left = profiles.Lower.Contours[0].Moves.Single(m => m.Start.X == -10 && m.End.X == -10);
        var above = profiles.Upper.Contours[0].Moves.Where(m => m.SourceIndex == left.Index && m.Source == MoveSource.Compensated).Single();
        Assert.Equal(left.Line, above.Line);
        Assert.Equal(-11, above.Start.X, 5);
        Assert.Equal(-11, above.End.X, 5);
        Assert.Equal(10, above.Start.Z, 9);

        // The second contour stands upright: the same on both faces, each at its height.
        Assert.Equal(2, profiles.Upper.Contours.Count);
        var upright = Assert.Single(profiles.Upper.Contours[1].Moves);
        Assert.Equal(profiles.Lower.Contours[1].Moves[0].Index, upright.SourceIndex);
        Assert.Equal((50.0, 60.0, 10.0, 10.0), (upright.Start.X, upright.End.X, upright.Start.Z, upright.End.Z));
        Assert.Equal(Enumerable.Range(0, profiles.Upper.Contours.Sum(c => c.Moves.Count)), profiles.Upper.Contours.SelectMany(c => c.Moves).Select(m => m.Index));

        // The taper can be measured between the two.
        var measured = PathMeasure.Between(PathPick.Element(left, left.Start), PathPick.Element(above, above.Start));
        Assert.Equal(1, measured.Values.Single(v => v.Label == "Distance XY").Value, 5);
        Assert.Equal(10, measured.Values.Single(v => v.Label == "Height").Value, 9);
        Assert.Equal(5.7105931375, measured.Values.Single(v => v.Label == "Wall from vertical").Value, 5);
    }

    [Theory]
    [InlineData("G51", 11)]
    [InlineData("G52", 9)]
    public void A_corner_rounded_with_R_keeps_its_radius_on_the_other_face(string taper, double half)
    {
        // The square again, clockwise: its corners with R on G01, then as arcs.
        string[] Round(params string[] path) =>
            ["H000 = +000000.100000;", "TP 0.;", "TN 10.;", "G92 X0 Y0;", "T91;", "G41 H000;", $"{taper} A0.;", "G01 Y10.;",
                "A5.7105931375;", .. path, "G50 A0.;", "G40 H000;", "G01 Y0.;", "T90;", "M02;"];
        var rounded = WireGeometry.Profiles(Run(Round("X10. R3.;", "Y-10. R3.;", "X-10. R3.;", "Y10. R3.;", "X0.;")))!;
        var arcs = rounded.Upper.Contours[0].Moves.Where(m => m.IsArc).ToList();
        Assert.Equal(4, arcs.Count);
        Assert.All(arcs, m => Assert.Equal(3, ArcMath.Radii(m).Item1, 6));
        Assert.All(arcs, m => Assert.Equal(half - 3, Math.Abs(m.Center.X), 5));
        var moves = rounded.Upper.Contours[0].Moves;
        for (int i = 1; i < moves.Count; i++)
            Assert.True(moves[i].Start.ApproximatelyEquals(moves[i - 1].End, 1e-6));
        Assert.Equal(half, moves.Max(m => m.End.X), 5);

        var cone = WireGeometry.Profiles(Run(Round("X7.;", "G02 X10. Y7. I0. J-3.;", "G01 Y-10.;", "X-10.;", "Y10.;", "X0.;")))!;
        Assert.Contains(cone.Upper.Contours[0].Moves, m => m.IsArc && Math.Abs(ArcMath.Radii(m).Item1 - (half - 7)) < 1e-5);
    }

    [Fact]
    public void The_program_plane_can_be_the_upper_profile()
    {
        var profiles = Assert.IsType<WireProfiles>(WireGeometry.Profiles(Run(Square("10.", "0."))));
        Assert.True(profiles.ProgramIsUpper);
        Assert.Equal((10.0, 0.0), (profiles.Upper.Z, profiles.Lower.Z));
        // Lower down the wire leans to the other side: into the square.
        Assert.Equal(-9, profiles.Lower.Contours[0].Moves.Min(m => m.Start.X), 5);
        Assert.True(profiles.Lower.Length < profiles.Upper.Length);
        Assert.Null(WireGeometry.Profiles(Run("G0 X0 Y0", "G1 X10 F100")));
    }

    [Fact]
    public void Offset_table_with_the_difference_from_the_register_before()
    {
        var tp = Run([.. Header, "G92 X0 Y0;", "T91;", "G01 X10;", "M02;"]);
        var rows = WireGeometry.OffsetTable(tp.Wire!);
        Assert.Equal(new[] { 0, 1, 2 }, rows.Select(r => r.Number));
        Assert.Null(rows[0].FromPrevious);
        Assert.Equal(0.00824, rows[1].FromPrevious!.Value, 9);
        Assert.Equal(-0.00263, rows[2].FromPrevious!.Value, 9);
        Assert.Contains("1ST", rows[1].Comment);
    }

    [Fact]
    public void Milling_programs_have_no_wire_contours()
    {
        Assert.Empty(WireGeometry.Contours(Run("G0 X0 Y0", "G1 X10 F100")));
    }

    private static List<(string Code, string Value)> Pairs(string dxf)
    {
        var lines = dxf.Split("\r\n");
        var pairs = new List<(string, string)>();
        for (int i = 0; i + 1 < lines.Length; i += 2)
            pairs.Add((lines[i].Trim(), lines[i + 1]));
        return pairs;
    }

    private static Dictionary<string, string> Entity(List<(string Code, string Value)> pairs, string type, int which = 0)
    {
        int start = pairs.Select((p, i) => (p, i)).Where(t => t.p.Code == "0" && t.p.Value == type).Skip(which).First().i;
        var fields = new Dictionary<string, string>();
        for (int i = start + 1; i < pairs.Count && pairs[i].Code != "0"; i++)
            fields[pairs[i].Code] = pairs[i].Value;
        return fields;
    }

    [Fact]
    public void Dxf_keeps_arcs_as_arcs()
    {
        var tp = Run("G17 G90 G0 X10 Y0", "G3 X0 Y10 I-10 J0 F100", "G2 X10 Y0 I0 J-10", "G2 X10 Y0 I-10 J0", "G1 X20");
        var text = new StringWriter();
        DxfWriter.Write(text, [new DxfLayer("Contour TP", tp.ProgrammedMoves, 1)]);
        var pairs = Pairs(text.ToString());

        Assert.Equal(("0", "EOF"), pairs[^1]);
        Assert.Contains(pairs, p => p is ("2", "CONTOUR_TP"));

        var ccw = Entity(pairs, "ARC", 0);
        Assert.Equal("CONTOUR_TP", ccw["8"]);
        Assert.Equal(0, double.Parse(ccw["10"], System.Globalization.CultureInfo.InvariantCulture), 9);
        Assert.Equal(10, double.Parse(ccw["40"], System.Globalization.CultureInfo.InvariantCulture), 9);
        Assert.Equal(0, double.Parse(ccw["50"], System.Globalization.CultureInfo.InvariantCulture), 9);
        Assert.Equal(90, double.Parse(ccw["51"], System.Globalization.CultureInfo.InvariantCulture), 9);

        // Clockwise from 90° to 0°: written counter-clockwise from 0° to 90°.
        var cw = Entity(pairs, "ARC", 1);
        Assert.Equal(0, double.Parse(cw["50"], System.Globalization.CultureInfo.InvariantCulture), 9);
        Assert.Equal(90, double.Parse(cw["51"], System.Globalization.CultureInfo.InvariantCulture), 9);

        var circle = Entity(pairs, "CIRCLE");
        Assert.Equal(10, double.Parse(circle["40"], System.Globalization.CultureInfo.InvariantCulture), 9);

        var line = Entity(pairs, "LINE");
        Assert.Equal(20, double.Parse(line["11"], System.Globalization.CultureInfo.InvariantCulture), 9);
        Assert.Single(pairs, p => p is ("0", "LINE")); // the rapid is left out
    }
}
