using CutSight.Core.Editing;
using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>Heidenhain cycles: values given as Q parameters, where CYCL CALL POS runs them, and how long M89 calls them.</summary>
public class HeidenhainCycleCallTests
{
    private const string Drilling = "CYCL DEF 200 DRILLING Q200=2 Q201=-10 Q206=100 Q202=10 Q210=0 Q203=+10 Q204=20 Q211=0";

    private static Toolpath Run(params string[] lines) => Interpreter.Run(
        $"BEGIN PGM T MM\nTOOL CALL \"D10 END MILL\" Z S2000 F300\n{string.Join("\n", lines)}\nEND PGM T MM");

    private static Toolpath RunIso(params string[] lines) => Interpreter.Run(
        "%T G71 *\nN10 T1 G17 S1000 F250*\n" + string.Join("\n", lines.Select((l, i) => $"N{20 + 10 * i} {l}*")) + "\nN99999999 %T G71 *");

    private static void NoProblems(Toolpath tp) =>
        Assert.DoesNotContain(tp.Diagnostics, d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning);

    private static List<(double X, double Y, double Z)> Ends(Toolpath tp, int line) => tp.Moves.Where(m => m.Line == line)
        .Select(m => (Math.Round(m.End.X, 4), Math.Round(m.End.Y, 4), Math.Round(m.End.Z, 4))).ToList();

    [Theory]
    [InlineData("CYCL DEF 253 SLOT ~\nQ215=0 ~\nQ218=60 ~\nQ219=14 ~\nQ368=0 ~\n{0} ~\nQ367=0 ~\nQ207=500 ~\nQ351=+1 ~\nQ201=-5 ~\nQ202=5 ~\nQ369=0 ~\nQ206=150 ~\nQ338=0 ~\nQ200=2 ~\nQ203=+0 ~\nQ204=50 ~\nQ366=0 ~\nQ385=500", "Q374", 90)]
    [InlineData("CYCL DEF 205 PECKING ~\nQ200=2 ~\nQ201=-40 ~\nQ206=150 ~\nQ202=15 ~\nQ203=+0 ~\nQ204=50 ~\nQ212=0.5 ~\nQ205=3 ~\nQ258=0.5 ~\nQ259=1 ~\nQ257=5 ~\nQ256=0.3 ~\nQ211=0 ~\n{0} ~\nQ253=750", "Q379", 7.5)]
    [InlineData("CYCL DEF 203 DRILLING ~\nQ200=2 ~\nQ201=-20 ~\nQ206=150 ~\nQ202=7 ~\nQ210=0 ~\nQ203=+0 ~\nQ204=50 ~\nQ212=1 ~\n{0} ~\nQ205=3 ~\nQ211=0 ~\nQ208=500 ~\nQ256=0.4", "Q213", 2)]
    public void A_cycle_value_given_by_a_parameter_counts_as_the_number(string cycle, string name, double value)
    {
        string[] Program(string written) => [FormattableString.Invariant($"Q5 = {value}"), "L X+20 Y+30 Z+80 R0 FMAX M3", .. string.Format(cycle, written).Split('\n'), "CYCL CALL"];
        var number = Run(Program(FormattableString.Invariant($"{name}={value}")));
        var parameter = Run(Program($"{name}=+Q5"));
        var formula = Run(Program($"{name}= Q5 * 1"));
        NoProblems(number);
        NoProblems(parameter);
        var other = Run(Program($"{name}=0"));
        Assert.NotEqual(number.Moves.Select(m => m.End), other.Moves.Select(m => m.End));
        Assert.Equal(number.Moves.Select(m => m.End), parameter.Moves.Select(m => m.End));
        Assert.Equal(number.Moves.Select(m => m.End), formula.Moves.Select(m => m.End));
    }

    [Fact]
    public void A_new_cycle_ends_m89()
    {
        var tp = Run(Drilling, "L X+0 Y+0 Z+50 R0 FMAX M3", "L X+10 FMAX M89", "L X+20 FMAX", Drilling, "L X+30 FMAX", "L X+40 FMAX M99");
        NoProblems(tp);
        Assert.Equal([10.0, 20, 40], tp.Moves.Where(m => Math.Abs(m.End.Z) < 1e-9).Select(m => m.End.X));
    }

    [Fact]
    public void A_datum_shift_leaves_m89_on()
    {
        var tp = Run(Drilling, "L X+0 Y+0 Z+50 R0 FMAX M3", "L X+10 FMAX M89", "CYCL DEF 7.0 DATUM SHIFT", "CYCL DEF 7.1 X+100", "L X+20 FMAX M99");
        NoProblems(tp);
        Assert.Equal([10.0, 120], tp.Moves.Where(m => Math.Abs(m.End.Z) < 1e-9).Select(m => m.End.X));
    }

    [Fact]
    public void Cycl_call_pos_goes_in_the_plane_first_and_then_down()
    {
        var tp = Run(Drilling, "L X+0 Y+0 Z+50 R0 FMAX M3", "CYCL CALL POS X+30 Y+25 Z+0 FMAX", "CYCL CALL POS X+70 Y+25 Z+0 F800");
        NoProblems(tp);
        Assert.Equal([(30, 25, 50), (30, 25, 12), (30, 25, 0), (30, 25, 30)], Ends(tp, 4));
        Assert.Equal([(70, 25, 30), (70, 25, 12), (70, 25, 0), (70, 25, 30)], Ends(tp, 5));
        var way = tp.Moves.First(m => m.Line == 5);
        Assert.Equal((MoveKind.Linear, 800.0), (way.Kind, way.Feed));
    }

    [Fact]
    public void Below_the_surface_cycl_call_pos_goes_up_first()
    {
        var tp = Run(Drilling, "L X+0 Y+0 Z+5 R0 FMAX M3", "CYCL CALL POS X+30 Y+25 Z+0 FMAX");
        NoProblems(tp);
        Assert.Equal([(0, 0, 30), (30, 25, 30), (30, 25, 12), (30, 25, 0), (30, 25, 30)], Ends(tp, 4));
    }

    [Fact]
    public void The_z_of_cycl_call_pos_shifts_the_cycle_for_that_call_only()
    {
        (double, double, double)[] hole = [(20, 10, 50), (20, 10, 7), (20, 10, -5), (20, 10, 25)];
        var tp = Run(Drilling, "L X+0 Y+0 Z+50 R0 FMAX M3", "CYCL CALL POS X+20 Y+10 Z-5 FMAX", "L X+40 FMAX M99");
        NoProblems(tp);
        Assert.Equal(hole, Ends(tp, 4));
        Assert.Equal([(40, 10, 25), (40, 10, 12), (40, 10, 0), (40, 10, 30)], Ends(tp, 5));

        var iso = RunIso("G00 G90 X+0 Y+0 Z+50 M03", "G200 Q200=2 Q201=-10 Q206=100 Q202=10 Q210=0 Q203=+10 Q204=20 Q211=0", "G79:G00 G90 X+20 Y+10 Z-5");
        NoProblems(iso);
        Assert.Equal(hole, Ends(iso, 4));
    }

    [Fact]
    public void Cycl_call_pos_in_turned_and_shifted_coordinates()
    {
        var tp = Run(Drilling, "CYCL DEF 7.0 DATUM SHIFT", "CYCL DEF 7.1 X+100 Z+1", "CYCL DEF 10.0 ROTATION", "CYCL DEF 10.1 ROT+90", "L X+0 Y+0 Z+50 R0 FMAX M3",
            "CYCL CALL POS X+20 Y+10 Z-5 FMAX", "L X+0 Y+0 FMAX");
        NoProblems(tp);
        Assert.Equal([(90, 20, 51), (90, 20, 8), (90, 20, -4), (90, 20, 26)], Ends(tp, 8));
        Assert.Equal([(100, 0, 26)], Ends(tp, 9));
    }

    [Fact]
    public void The_start_point_of_a_face_milling_cycle_counts_from_the_position_of_the_call()
    {
        string Face(string from) => $"CYCL DEF 232 FACE Q389=2 Q225={from} Q226=+0 Q227=+2 Q386=+0 Q218=60 Q219=30 Q202=2 Q369=0 Q370=1 Q207=500 Q385=500 Q253=750 Q200=2 Q357=2 Q204=50";
        var called = Run(Face("+5"), "L X+0 Y+0 Z+50 R0 FMAX M3", "CYCL CALL POS X+20 Y+0 Z-1 FMAX");
        var written = Run(Face("+25").Replace("Q227=+2", "Q227=+1").Replace("Q386=+0", "Q386=-1"), "L X+0 Y+0 Z+50 R0 FMAX M3", "L X+20 FMAX", "CYCL CALL");
        Assert.Equal(written.Moves.Where(m => m.Line >= 4).Select(m => m.End), called.Moves.Where(m => m.Line >= 4).Select(m => m.End));
    }

    [Fact]
    public void The_z_of_cycl_call_pos_shifts_a_contour_cycle_too()
    {
        Toolpath Contour(string call) => Run("CYCL DEF 14.0 CONTOUR", "CYCL DEF 14.1 CONTOUR LABEL1", "CYCL DEF 20 CONTOUR DATA Q1=-4 Q2=1 Q3=+0 Q4=+0 Q5=+0 Q6=2 Q7=+20 Q8=0 Q9=+1",
            "CYCL DEF 22 ROUGH-OUT Q10=-4 Q11=100 Q12=300 Q18=0 Q19=0 Q208=500 Q401=100 Q404=0", "L X+0 Y+0 Z+50 R0 FMAX M3", call, "L X+1 Y+1 FMAX M30",
            "LBL 1", "L X-20 Y-20 RR", "L Y+20", "L X+20", "L Y-20", "L X-20", "LBL 0");
        var plain = Contour("CYCL CALL");
        var shifted = Contour("CYCL CALL POS X+0 Y+0 Z-3 FMAX");
        NoProblems(plain);
        NoProblems(shifted);
        Assert.Equal(-4, plain.Moves.Min(m => m.End.Z), 6);
        Assert.Equal(-7, shifted.Moves.Min(m => m.End.Z), 6);
        Assert.Equal(1, shifted.Moves[^1].End.X, 6);
        Assert.Contains(Contour("CYCL CALL POS X+5 Y+0 Z+0 FMAX").Diagnostics, d => d.Severity == DiagnosticSeverity.Warning && d.Message.Contains("not shifted"));
    }

    [Fact]
    public void The_position_of_a_cycle_call_is_shifted_mirrored_and_turned_with_the_program()
    {
        string program = $"0 BEGIN PGM T MM\n1 TOOL CALL 1 Z S2000 F300\n2 L X+1 Y+2 Z+50 R0 FMAX M3\n3 {Drilling}\n4 CYCL CALL POS X+30 Y+25 Z-5 FMAX\n5 END PGM T MM\n";
        string Done(ProgramEdit edit)
        {
            Assert.Null(edit.Refusal);
            return edit.Apply();
        }
        string shifted = Done(OriginShift.Run(program, new Vec3(5, 0, 3)));
        Assert.Contains("Q203=+13", shifted);
        Assert.Contains("4 CYCL CALL POS X+35 Y+25 Z-5 FMAX\n", shifted);
        Assert.Contains("4 CYCL CALL POS X-30 Y+25 Z-5 FMAX\n", Done(PathTransform.Mirror(program, true)));
        Assert.Contains("4 CYCL CALL POS X-25 Y+30 Z-5 FMAX\n", Done(PathTransform.Rotate(program, 90)));
    }
}
