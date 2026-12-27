using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>Tilted working planes: Heidenhain PLANE and cycle 19, Fanuc G68.2. The moves are shown where they are on the part.</summary>
public class TiltedPlaneTests
{
    private static readonly double Half = Math.Sqrt(0.5);

    private static Toolpath Klartext(params string[] lines) => Interpreter.Run("0 BEGIN PGM TEST MM\n"
        + string.Join("\n", new[] { "TOOL CALL 1 Z S2000 F200 ; D10 END MILL", "L X+0 Y+0 Z+50 R0 FMAX M3" }.Concat(lines).Select((l, i) => $"{i + 1} {l}"))
        + "\n99 END PGM TEST MM");

    private static void Near(double x, double y, double z, Vec3 p) => Assert.True((p - new Vec3(x, y, z)).Length < 1e-6, $"expected {x} {y} {z}, was {p}");

    private static void OnlyTheTiltIsSaid(Toolpath tp)
    {
        Assert.DoesNotContain(tp.Diagnostics, d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning);
        Assert.Single(tp.Diagnostics, d => d.Message.StartsWith("Tilted working plane"));
    }

    [Fact]
    public void Moves_in_the_plane_are_shown_on_the_part_about_the_datum_in_force()
    {
        var tp = Klartext("CYCL DEF 7.0 DATUM SHIFT", "CYCL DEF 7.1 X+100", "CYCL DEF 7.2 Z-20", "PLANE SPATIAL SPA+0 SPB+90 SPC+0 STAY",
            "L B+Q121 C+Q122 R0 FMAX", "L X+10 Y+5 R0 FMAX", "L Z+2 FMAX", "L Z-3 F AUTO", "PLANE RESET STAY", "L B+0 C+0 R0 FMAX", "CYCL DEF 7.0", "CYCL DEF 7.1 X+0", "CYCL DEF 7.2 Z+0",
            "L Z+60 R0 FMAX", "L X+1 Y+2 R0 FMAX M30");
        Assert.DoesNotContain(tp.Diagnostics, d => d.Severity != DiagnosticSeverity.Info);
        // B+90: the plane's X points down, its Z (the tool) along the part's X.
        var down = tp.Moves.Single(m => m.Kind == MoveKind.Linear);
        Near(102, 5, -30, down.Start);
        Near(97, 5, -30, down.End);
        Near(1, 0, 0, down.Frame!.Z);
        Near(1, 2, 60, tp.Moves[^1].End);
        Assert.Null(tp.Moves[^1].Frame);
        for (int i = 1; i < tp.Moves.Count; i++) // where the tool is when the plane turns, the path goes on
            Assert.True((tp.Moves[i].Start - tp.Moves[i - 1].End).Length < 1e-6);
    }

    [Fact]
    public void Every_way_to_give_the_plane_gives_the_same_one()
    {
        // About X by 30°, seen from the datum.
        double c = Math.Cos(Math.PI / 6), s = Math.Sin(Math.PI / 6);
        foreach (string plane in new[]
        {
            "PLANE SPATIAL SPA+30 SPB+0 SPC+0 TURN MB MAX FMAX SEQ-", "PLANE EULER EULPR+0 EULNU+30 EULROT+0 STAY", "PLANE RELATIV SPA+30 STAY",
            FormattableString.Invariant($"PLANE VECTOR BX+1 BY+0 BZ+0 NX+0 NY{-s:0.000000000} NZ{c:+0.000000000} STAY"),
            FormattableString.Invariant($"PLANE POINTS P1X+0 P1Y+0 P1Z+20 P2X+30 P2Y+0 P2Z+20 P3X+0 P3Y{c:+0.000000000} P3Z{20 + s:+0.000000000} MOVE DIST50 F900"),
            "PLANE AXIAL A+30 STAY",
        })
        {
            var tp = Klartext(plane, "L X+7 Y+10 Z+0 R0 F500");
            OnlyTheTiltIsSaid(tp);
            Near(7, 10 * c, 10 * s, tp.Moves[^1].End);
        }
    }

    [Fact]
    public void Spatial_angles_turn_about_the_axes_of_the_part_in_turn()
    {
        // A+90 takes the plane's Y to Z, then C+90 takes X to Y.
        var tp = Klartext("PLANE SPATIAL SPA+90 SPB+0 SPC+90 STAY", "L X+1 Y+2 Z+3 R0 F500");
        Near(3, 1, 2, tp.Moves[^1].End);
    }

    [Fact]
    public void A_relative_plane_turns_the_one_in_force_with_its_datum()
    {
        var tp = Klartext("PLANE SPATIAL SPA+0 SPB+0 SPC+90 STAY", "CYCL DEF 7.0", "CYCL DEF 7.1 X+10", "PLANE RELATIV SPB+90 STAY", "L X+1 Y+0 Z+4 R0 F500",
            "PLANE RESET STAY", "L X+3 Y+4 Z+5 F500");
        // C+90 with the datum 10 along its X (the part's Y); then B+90 about that point.
        Near(0, 14, -1, tp.Moves[^3].End);
        Assert.True(tp.Moves[^2].NotCutting); // the axes turn back
        Near(3, 4, 5, tp.Moves[^1].End);
    }

    [Fact]
    public void Arcs_compensation_and_cycles_work_in_the_plane()
    {
        var tp = Klartext("PLANE SPATIAL SPA+0 SPB+45 SPC+0 STAY", "L X-30 Y+0 R0 FMAX", "L Z-1 F200", "L X-20 RL F300", "CC X+0 Y+0", "C X+20 Y+0 DR-",
            "L X+30 R0", "L Z+50 R0 FMAX", "CYCL DEF 200 DRILLING Q200=2 Q201=-10 Q206=150 Q202=20 Q210=0 Q203=+0 Q204=20 Q211=0", "L X+5 Y+6 R0 FMAX M99", "PLANE RESET STAY");
        OnlyTheTiltIsSaid(tp);
        var arc = tp.ProgrammedMoves.Single(m => m.IsArc);
        Assert.Equal(20, ArcMath.Radii(arc).Start, 6);
        Assert.Equal(25, ArcMath.Radii(tp.Moves.Single(m => m.IsArc && m.Source == MoveSource.Compensated)).Start, 6); // outside, by the radius
        // The top of the arc: Y20 in the plane, and Z-1 of it.
        Near(-Half, 20, -Half, ArcMath.PointAt(arc, 0.5));
        Assert.All(ArcMath.Tessellate(arc), p => Assert.Equal(-1, arc.Frame!.ToPlane(p).Z, 6));
        Assert.Equal(20, ArcMath.Bounds(arc).Max.Y, 2);
        Assert.Equal(20 * Math.PI, arc.Length, 6);
        var drill = tp.Moves.Last(m => m.Kind == MoveKind.Linear);
        Near(-Half, 0, -Half, (drill.End - drill.Start) * (1 / drill.Length));
        Near(5, 6, -10, drill.Frame!.ToPlane(drill.End));
    }

    [Fact]
    public void Turned_about_the_tool_only_the_stock_is_cut_as_usual()
    {
        var turned = Klartext("BLK FORM 0.1 Z X-50 Y-50 Z-10", "BLK FORM 0.2 X+50 Y+50 Z+0", "PLANE SPATIAL SPA+0 SPB+0 SPC+90 TURN FMAX", "L X+20 Y+0 R0 FMAX", "L Z-5 F200",
            "CC X+0 Y+0", "C X-20 Y+0 DR+", "L Z+50 R0 FMAX", "PLANE RESET STAY");
        Assert.DoesNotContain(turned.Diagnostics, d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning);
        Assert.All(turned.Moves, m => Assert.Null(m.Frame));
        var (map, _) = MaterialSimulation.RunAll(turned, StockBox.Automatic(turned)!, 200);
        Assert.Equal(-5, map.HeightAt(-20, 0)!.Value, 3); // round from Y+20 over X-20 to Y-20
        Assert.Equal(0, map.HeightAt(20, 0)!.Value, 3);
    }

    [Fact]
    public void After_the_turn_the_tool_is_no_lower_than_before()
    {
        // Drawn back to Z50, the tool would be 50 beside the part seen from its side, and at Z-20 seen from the top again.
        var tp = Klartext("PLANE SPATIAL SPA+0 SPB+90 SPC+0 STAY", "L X+20 Y+0 R0 FMAX", "L Z+3 FMAX", "L Z+40 FMAX", "PLANE RESET STAY", "L X+0 Y+0 R0 FMAX");
        var turns = tp.Moves.Where(m => m.NotCutting).ToList();
        Assert.Equal(2, turns.Count);
        Near(0, 0, 50, turns[0].Start);
        Near(50, 0, 50, turns[0].End);
        Near(40, 0, -20, turns[1].Start);
        Near(40, 0, 40, turns[1].End);
        Near(0, 0, 40, tp.Moves[^1].End);
        // Not when it is already as high, or the tool stands the same way.
        Assert.DoesNotContain(Klartext("PLANE SPATIAL SPA+0 SPB+0 SPC+30 STAY", "L X+20 Y+0 R0 FMAX").Moves, m => m.NotCutting);
    }

    [Fact]
    public void Tilted_moves_cut_the_stock_from_their_side()
    {
        var tp = Klartext("BLK FORM 0.1 Z X-50 Y-50 Z-10", "BLK FORM 0.2 X+50 Y+50 Z+0", "L X+30 Y+30 FMAX", "L Z-5 F200", "L Z+50 R0 FMAX",
            "PLANE SPATIAL SPA+0 SPB+45 SPC+0 STAY", "L X+0 Y+0 R0 FMAX", "L Z-5 F200", "L X+20 F200", "PLANE RESET STAY");
        var (map, collisions) = MaterialSimulation.RunAll(tp, StockBox.Automatic(tp)!, 200);
        Assert.DoesNotContain(collisions, c => c.Kind == CollisionKind.Rapid);
        Assert.Equal(-5, map.HeightAt(30, 30)!.Value, 3);
        Assert.False(StockProbe.ForAll(tp, map).IsMaterial(new Vec3(30, 30, -1)));
        Assert.False(StockProbe.ForAll(tp, map).IsMaterial(new Vec3(0, 0, -1)));
        Assert.True(StockProbe.ForAll(tp, map).IsMaterial(new Vec3(0, 0, -9.9)));
        Assert.True(StockProbe.ForAll(tp, map).IsMaterial(new Vec3(-20, 0, -1)));
    }

    [Fact]
    public void Cycle_19_and_its_G80_form_in_ISO()
    {
        var tp = Klartext("CYCL DEF 19.0 WORKING PLANE", "CYCL DEF 19.1 A+0 B+90 C+0", "L A+Q120 B+Q121 R0 FMAX", "L X+10 Y+5 Z+1 R0 F500",
            "CYCL DEF 19.0 WORKING PLANE", "CYCL DEF 19.1 A+0 B+0 C+0", "CYCL DEF 19.0 WORKING PLANE", "CYCL DEF 19.1", "L X+10 Y+5 Z+1 F500");
        OnlyTheTiltIsSaid(tp);
        Near(1, 5, -10, tp.Moves.Last(m => m.Frame is not null && !m.NotCutting).End);
        Near(10, 5, 1, tp.Moves[^1].End);

        var iso = Interpreter.Run("%T G71 *\nN10 T1 G17 S1000 *\nN20 G00 G90 G40 Z+50 M3 *\nN30 G80 A+0 B+90 C+0 *\nN40 G01 X+10 Y+5 Z+1 F500 *\nN50 G80 *\n"
            + "N60 PLANE SPATIAL SPA+90 SPB+0 SPC+0 STAY *\nN70 G01 X+1 Y+2 Z+3 *\nN80 PLANE RESET STAY *\nN90 G01 X+7 Y+8 Z+9 *\nN99999999 %T G71 *");
        Assert.Equal(new[] { new Vec3(1, 5, -10), new Vec3(1, -3, 2), new Vec3(7, 8, 9) },
            iso.Moves.Where(m => m.Kind == MoveKind.Linear).Select(m => new Vec3(Math.Round(m.End.X, 6), Math.Round(m.End.Y, 6), Math.Round(m.End.Z, 6))));
    }

    [Fact]
    public void What_does_not_give_a_plane_is_said()
    {
        foreach (var (line, message) in new[]
        {
            ("PLANE VECTOR BX+0 BY+0 BZ+1 NX+0 NY+0 NZ+1 STAY", "does not give a plane"),
            ("PLANE PROJECTED PROPR+24 PROMIN+24 ROT+30 STAY", "PROJECTED is not simulated"),
            ("PLANE AXIAL IB+10 STAY", "incremental"),
        })
        {
            var tp = Klartext(line, "L X+1 Y+2 Z+3 R0 F500");
            Assert.Contains(tp.Diagnostics, d => d.Message.Contains(message));
            Near(1, 2, 3, tp.Moves[^1].End);
        }
    }
}
