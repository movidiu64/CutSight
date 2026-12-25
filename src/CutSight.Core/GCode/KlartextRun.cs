using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.GCode;

/// <summary>What the lines of a Klartext program do that has no ISO block: FK contours, and contours by formula.</summary>
public sealed partial class Interpreter
{
    /// <summary>The feed a contour is drawn with when its program gives none (mm/min).</summary>
    private const double ContourFeed = 1000;

    /// <summary><see cref="ContourCycle.Depth"/> of a formula that is drawn on its own, without a cycle: never reached by calls.</summary>
    private const int Unclosed = -1;

    /// <summary>
    /// A program that others read (a contour, or a formula for SEL CONTOUR), opened on its own: its outline is drawn, and
    /// what it lacks, like the feed, is no mistake. False when nothing can be drawn.
    /// </summary>
    private static bool StartContourAlone(KlartextRole role, string[] lines, State s)
    {
        var (parameters, line) = KlartextPrograms.ParametersFromOutside(lines);
        string names = string.Join(", ", parameters.Take(8).Select(q => $"Q{q}")) + (parameters.Count > 8 ? " …" : "");
        if (role == KlartextRole.Formula)
        {
            int first = Math.Max(0, Array.FindIndex(lines, l => l.Contains("DECLARE", StringComparison.OrdinalIgnoreCase)));
            s.Info(first, "Contour formula: another program names this one with SEL CONTOUR and mills the contour (cycles 21–24). Its outline is drawn here.");
            s.ContourCycle = new ContourCycle
            {
                Cycle = 0,
                Line = first,
                Labels = [],
                IsProgram = true,
                FirstMove = 0,
                Shift = s.Shift,
                Restore = RestorePoint(s, withParameters: false),
                Depth = Unclosed,
            };
            return true;
        }
        LocalText contour = "Contour description, without a tool, depth or feed: another program reads it (DECLARE CONTOUR, CONTOUR DEF or CALL PGM).";
        if (parameters.Count > 0)
        {
            s.Info(line, $"{contour} {names} {parameters.Count:gets its value|get their values} there, so there is nothing to draw here: open that program to see the contour.");
            return false;
        }
        s.Info(0, $"{contour} Its outline is drawn here.");
        s.Feed = ContourFeed;
        return true;
    }

    /// <summary>The outline of the area a formula gives, each layer where it begins.</summary>
    private void DrawFormula(State s)
    {
        var cycle = s.ContourCycle!;
        s.ContourCycle = null;
        RemoveMoves(cycle.FirstMove, s);
        cycle.Restore();
        if (cycle.Failed || cycle.Rule is not { } rule)
            return;
        if (!cycle.HasFormula && cycle.Rules.Count > 1)
            s.Warning(cycle.Line, "There is no contour formula (QC10 = QC1 | QC2 …): only the subcontour declared last is used.");
        double whole = rule.Depths(0).Append(0).Max() + 1, above = 0; // the depth of the cycle is not known here
        var curves = rule.Contours().ToList();
        var path = new ContourPath(s, cycle.Line);
        bool isEmpty = true;
        foreach (double depth in rule.Depths(whole).Where(d => d > 1e-9).Distinct().Order())
        {
            double middle = (above + depth) / 2;
            foreach (var wall in new ContourArea(curves, p => rule.IsInside(p, middle, whole), _options.CancellationToken).Walls)
            {
                isEmpty = false;
                path.RapidTo(Math.Max(path.Height, 0));
                path.Rapid(wall[0].Start);
                path.RapidTo(-above);
                foreach (var curve in wall)
                    path.Follow(curve, ContourFeed);
            }
            above = depth;
        }
        if (isEmpty)
            s.Warning(cycle.Line, "The contour formula leaves no area.");
        path.Finish();
    }

    private static void KlartextLine(KlartextNotes klartext, int line, State s)
    {
        if (klartext.Fk?.IsStart(line) == true)
            WorkOutFk(klartext.Fk, line, s);
        if (klartext.Patterns.TryGetValue(line, out var pattern))
            ChoosePattern(pattern, line, s);
        if (klartext.Declarations.TryGetValue(line, out var declaration))
        {
            if (s.ContourCycle is { IsProgram: true, DeclarationDepth: 0 })
                s.Declared = declaration;
            else
                s.WarnOnce("hh-declare", line, "DECLARE CONTOUR belongs in the program that SEL CONTOUR names; it is left out here.");
        }
        if (klartext.Formulas.TryGetValue(line, out var formula))
        {
            if (s.ContourCycle is { Depth: Unclosed } alone)
                alone.Line = line;
            if (s.ContourCycle is { IsProgram: true, DeclarationDepth: 0 } cycle)
                SetContourRule(cycle, formula.Designator, formula.Formula, line, s);
            else
                s.WarnOnce("hh-formula", line, "A contour formula (QC… =) belongs in the program that SEL CONTOUR names; it is left out here.");
        }
    }

    /// <summary>The FK contour that starts here, from where the tool is; its blocks read their coordinates from <see cref="State.FkValues"/>.</summary>
    private static void WorkOutFk(KlartextFk fk, int line, State s)
    {
        double unit = s.Inch ? 25.4 : 1;
        (double X, double Y)? arriving = null;
        if (s.LastProgrammed is { Plane: Plane.XY } last && PlanarLength(last) > 1e-9 && PlanarDistance(last.End, s.Position) < 1e-6)
            arriving = Direction(last, atEnd: true);
        var contour = fk.Solve(line, s.Position.X / unit, s.Position.Y / unit, arriving,
            q => s.Q.TryGetValue(q, out double value) && double.IsFinite(value) ? value : null);
        foreach (int old in fk.LinesOf(line))
        {
            for (int word = 0; word < 4; word++)
                s.FkValues.Remove(KlartextFk.Variable(old, word));
        }
        foreach (var move in contour.Moves)
        {
            s.FkValues[KlartextFk.Variable(move.Line, 0)] = move.X;
            s.FkValues[KlartextFk.Variable(move.Line, 1)] = move.Y;
            s.FkValues[KlartextFk.Variable(move.Line, 2)] = move.CentreX;
            s.FkValues[KlartextFk.Variable(move.Line, 3)] = move.CentreY;
        }
        foreach (var (at, note) in contour.Notes)
            s.WarnOnce($"fk-{at}-{note}", at, note);
    }

    /// <summary>A program (DECLARE CONTOUR) is about to run as a subcontour.</summary>
    private static void StartDeclaration(ContourDeclaration declaration, int depth, State s)
    {
        var cycle = s.ContourCycle!;
        cycle.Declaration = declaration;
        cycle.DeclarationDepth = depth;
        RemoveMoves(cycle.FirstMove, s); // the program with the formula draws nothing itself
        PutNowhere(s);
    }

    private void ReadDeclaration(State s)
    {
        var cycle = s.ContourCycle!;
        cycle.DeclarationDepth = 0;
        var (designator, _, depth) = cycle.Declaration;
        if (ReadContour($"QC{designator}", s) is { } read)
            cycle.Rules[designator] = cycle.Rule = new ContourRule(read.Curves, ContourDepth(depth, s));
    }

    /// <summary>DEPTH of a subcontour, mm below the surface.</summary>
    private static double ContourDepth(QValue depth, State s) => Math.Abs(depth.In(s.QValueOf)) * (s.Inch ? 25.4 : 1);

    private static void SetContourRule(ContourCycle cycle, int designator, ContourFormula formula, int line, State s)
    {
        LocalText? problem = null;
        if (Build(formula) is { } rule)
        {
            cycle.Rules[designator] = cycle.Rule = rule;
            cycle.HasFormula = true;
            return;
        }
        s.Error(line, $"The contour formula of QC{designator}: {problem}; nothing is machined.");
        cycle.Failed = true;

        ContourRule? Build(ContourFormula part)
        {
            if (part.Left is null || part.Right is null)
            {
                if (!cycle.Rules.TryGetValue(part.Designator, out var known))
                    problem ??= $"QC{part.Designator} is not declared before it";
                return known;
            }
            if (Build(part.Left) is not { } left || Build(part.Right) is not { } right)
                return null;
            if (left.Size + right.Size <= ContourRule.MaxSize)
                return new ContourRule(left, part.Operator, right);
            problem ??= $"more than {ContourRule.MaxSize} subcontours";
            return null;
        }
    }
}
