using System.Globalization;
using System.Text;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Solids;

namespace CutSight.Core.Export;

/// <summary>Writes solid bodies as a STEP file (ISO 10303-21, AP214), in millimetres.</summary>
public sealed partial class StepWriter
{
    private readonly TextWriter _to;
    private readonly Dictionary<Vec3, int> _directions = [];
    private readonly Dictionary<(Vec3, int), int> _points = [];
    private readonly Dictionary<SolidCorner, int> _corners = [];
    private readonly Dictionary<SolidEdge, int> _edges = [];
    private int _last;

    private StepWriter(TextWriter to) => _to = to;

    /// <param name="name">Of the part, as CAD shows it.</param>
    public static void Write(TextWriter to, SolidShape shape, string name, DateTime now)
    {
        to.NewLine = "\n";
        var i = CultureInfo.InvariantCulture;
        name = Text(name);
        to.WriteLine("ISO-10303-21;");
        to.WriteLine("HEADER;");
        to.WriteLine("FILE_DESCRIPTION(('Stock cut by a program, from CutSight'),'2;1');");
        to.WriteLine(string.Create(i, $"FILE_NAME('{name}','{now:yyyy-MM-ddTHH:mm:ss}',(''),(''),'CutSight','CutSight','');"));
        to.WriteLine("FILE_SCHEMA(('AUTOMOTIVE_DESIGN { 1 0 10303 214 1 1 1 1 }'));");
        to.WriteLine("ENDSEC;");
        to.WriteLine("DATA;");
        new StepWriter(to).Part(shape, name);
        to.WriteLine("ENDSEC;");
        to.WriteLine("END-ISO-10303-21;");
    }

    private void Part(SolidShape shape, string name)
    {
        int application = Add("APPLICATION_CONTEXT('core data for automotive mechanical design processes')");
        Add($"APPLICATION_PROTOCOL_DEFINITION('international standard','automotive_design',2000,#{application})");
        int context = Add($"PRODUCT_CONTEXT('',#{application},'mechanical')");
        int product = Add($"PRODUCT('{name}','{name}','',(#{context}))");
        Add($"PRODUCT_RELATED_PRODUCT_CATEGORY('part',$,(#{product}))");
        int formation = Add($"PRODUCT_DEFINITION_FORMATION('','',#{product})");
        int stage = Add($"PRODUCT_DEFINITION_CONTEXT('part definition',#{application},'design')");
        int definition = Add($"PRODUCT_DEFINITION('design','',#{formation},#{stage})");
        int whole = Add($"PRODUCT_DEFINITION_SHAPE('','',#{definition})");
        int length = Add("(LENGTH_UNIT()NAMED_UNIT(*)SI_UNIT(.MILLI.,.METRE.))");
        int angle = Add("(NAMED_UNIT(*)PLANE_ANGLE_UNIT()SI_UNIT($,.RADIAN.))");
        int solidAngle = Add("(NAMED_UNIT(*)SI_UNIT($,.STERADIAN.)SOLID_ANGLE_UNIT())");
        int within = Add($"UNCERTAINTY_MEASURE_WITH_UNIT(LENGTH_MEASURE({Number(shape.Within)}),#{length},'distance_accuracy_value','')");
        int units = Add($"(GEOMETRIC_REPRESENTATION_CONTEXT(3)GLOBAL_UNCERTAINTY_ASSIGNED_CONTEXT((#{within}))"
            + $"GLOBAL_UNIT_ASSIGNED_CONTEXT((#{length},#{angle},#{solidAngle}))REPRESENTATION_CONTEXT('',''))");
        TurnCircles(shape);
        var items = new List<int> { Place(Vec3.Zero, new(0, 0, 1), new(1, 0, 0)) };
        for (int n = 0; n < shape.Bodies.Count; n++)
            items.Add(Body(shape.Bodies[n], shape.Bodies.Count == 1 ? name : $"{name} {n + 1}"));
        int all = Add($"ADVANCED_BREP_SHAPE_REPRESENTATION('{name}',({List(items)}),#{units})");
        Add($"SHAPE_DEFINITION_REPRESENTATION(#{whole},#{all})");
    }

    private int Body(SolidBody body, string name)
    {
        int outer = Shell(body.Faces);
        if (body.Hollows.Count == 0)
            return Add($"MANIFOLD_SOLID_BREP('{name}',#{outer})");
        // Round a hollow the shell is given as that of the space, and turned.
        var hollows = body.Hollows.Select(h => Add($"ORIENTED_CLOSED_SHELL('',*,#{Shell(h)},.T.)")).ToList();
        return Add($"BREP_WITH_VOIDS('{name}',#{outer},({List(hollows)}))");
    }

    private int Shell(IReadOnlyList<SolidFace> faces) => Add($"CLOSED_SHELL('',({List([.. faces.Select(Face)])}))");

    private int Face(SolidFace face)
    {
        var bounds = new List<int>();
        var open = CutOpen(face);
        if (open is { } cut)
        {
            bounds.Add(Add($"FACE_OUTER_BOUND('',#{Loop(cut.Loop)},.T.)"));
        }
        else
        {
            int outer = face.Model.Shape == FaceShape.Plane ? Outer(face) : face.Loops.Count == 1 && face.Tip is null ? 0 : -1;
            for (int n = 0; n < face.Loops.Count; n++)
                bounds.Add(Add($"{(n == outer ? "FACE_OUTER_BOUND" : "FACE_BOUND")}('',#{Loop(face.Loops[n])},.T.)"));
            if (face.Tip is { } tip)
                bounds.Add(Add($"FACE_BOUND('',#{Add($"VERTEX_LOOP('',#{Corner(tip)})")},.T.)"));
        }
        (Vec3 Axis, Vec3 First)? along = open is { } around ? (around.Axis, around.First) : face.Model.Shape == FaceShape.Sphere ? AwayFromPoles(face) : null;
        int surface = Surface(along is { } round ? face.Model with { Axis = round.Axis } : face.Model, along?.First, out bool inwards);
        return Add($"ADVANCED_FACE('',({List(bounds)}),#{surface},{(face.Hollow == inwards ? ".T." : ".F.")})");
    }

    private int Loop(IEnumerable<(SolidEdge Edge, bool Forward)> edges) =>
        Add($"EDGE_LOOP('',({List([.. edges.Select(e => Add($"ORIENTED_EDGE('',*,*,#{Edge(e.Edge)},{(e.Forward ? ".T." : ".F.")})"))])}))");

    /// <summary>The loop round the others: the one that goes farthest.</summary>
    private static int Outer(SolidFace face)
    {
        if (face.Loops.Count < 2)
            return 0;
        var (u, v) = FaceFit.Across(face.Model.Axis);
        return Enumerable.Range(0, face.Loops.Count).MaxBy(n =>
        {
            var points = face.Loops[n].SelectMany(e => Points(e.Edge)).ToList();
            double Wide(Vec3 way) => points.Max(p => Vec3.Dot(p, way)) - points.Min(p => Vec3.Dot(p, way));
            return Wide(u) + Wide(v);
        });

        static IEnumerable<Vec3> Points(SolidEdge edge) => edge.Curve switch
        {
            SolidSpline s => s.Points,
            SolidCircle c => Places(edge, c),
            _ => [edge.A.At, edge.B.At],
        };
    }

    /// <summary>Places on an edge that is a part of a circle.</summary>
    internal static IEnumerable<Vec3> Places(SolidEdge edge, SolidCircle circle, int count = 16)
    {
        var from = edge.A.At - circle.Centre;
        var side = Vec3.Cross(circle.Axis, from);
        var to = edge.B.At - circle.Centre;
        double turn = ReferenceEquals(edge.A, edge.B) ? 2 * Math.PI : Math.Atan2(Vec3.Dot(to, side), Vec3.Dot(to, from));
        if (turn <= 0)
            turn += 2 * Math.PI;
        for (int k = 0; k <= count; k++)
            yield return circle.Centre + from * Math.Cos(turn * k / count) + side * Math.Sin(turn * k / count);
    }

    /// <summary>
    /// A round that is larger than the circle it goes along, as from the axis to the axis: as a torus it would cut through itself, and programs take
    /// another part of it for the face.
    /// </summary>
    private int Revolved(FaceModel m, Vec3 u)
    {
        double end = Math.Acos(-m.Radius / m.Round);
        int circle = Add($"CIRCLE('',#{Place(m.Centre + u * m.Radius, Vec3.Cross(u, m.Axis), u, 15)},{Number(m.Round, 15)})");
        int arc = Add($"TRIMMED_CURVE('',#{circle},(PARAMETER_VALUE({Number(-end, 15)})),(PARAMETER_VALUE({Number(end, 15)})),.T.,.PARAMETER.)");
        return Add($"SURFACE_OF_REVOLUTION('',#{arc},#{Add($"AXIS1_PLACEMENT('',#{Point(m.Centre, 15)},#{Direction(m.Axis)})")})");
    }

    /// <param name="first">Where it starts round its axis, when that matters.</param>
    /// <param name="inwards">The direction of the surface, as STEP has it, is against that of the model.</param>
    private int Surface(FaceModel m, Vec3? first, out bool inwards)
    {
        inwards = false;
        var u = first ?? FaceFit.Across(m.Axis).U;
        switch (m.Shape)
        {
            case FaceShape.Plane:
                return Add($"PLANE('',#{Place(m.Centre, m.Axis, u)})");
            case FaceShape.Cylinder:
                return Add($"CYLINDRICAL_SURFACE('',#{Place(m.Centre, m.Axis, u)},{Number(m.Radius)})");
            case FaceShape.Sphere:
                return Add($"SPHERICAL_SURFACE('',#{Place(m.Centre, m.Axis, u)},{Number(m.Radius)})");
            case FaceShape.Torus when m.Radius < m.Round:
                return Revolved(m, u);
            case FaceShape.Torus:
                return Add($"TOROIDAL_SURFACE('',#{Place(m.Centre, m.Axis, u)},{Number(m.Radius)},{Number(m.Round)})");
            case FaceShape.Cone:
                // It always opens along its axis there.
                var axis = m.Slope < 0 ? m.Axis * -1 : m.Axis;
                return Add($"CONICAL_SURFACE('',#{Place(m.Centre, axis, u)},{Number(m.Radius)},{Number(Math.Abs(m.Slope))})");
            default:
                throw new ArgumentException("A face that is none of the known ones has to be divided into flat ones first.");
        }
    }

    private int Edge(SolidEdge edge)
    {
        if (_edges.TryGetValue(edge, out int known))
            return known;
        int curve;
        switch (edge.Curve)
        {
            case SolidCircle c:
                curve = Add($"CIRCLE('',#{Place(c.Centre, c.Axis, (At(edge.A) - c.Centre).Unit())},{Number(c.Radius)})");
                break;
            case SolidSpline s:
                var (poles, knots) = s.Bent();
                bool closed = ReferenceEquals(edge.A, edge.B);
                curve = Add($"B_SPLINE_CURVE_WITH_KNOTS('',3,({List([.. poles.Select(p => Point(p))])}),.UNSPECIFIED.,{(closed ? ".T." : ".F.")},.F.,"
                    + $"({string.Join(',', knots.Select(k => k.Times))}),({string.Join(',', knots.Select(k => Number(k.At)))}),.UNSPECIFIED.)");
                break;
            default:
                var way = At(edge.B) - At(edge.A);
                curve = Add($"LINE('',#{Point(At(edge.A))},#{Add($"VECTOR('',#{Direction(way.Unit())},1.)")})");
                break;
        }
        return _edges[edge] = Add($"EDGE_CURVE('',#{Corner(edge.A)},#{Corner(edge.B)},#{curve},.T.)");
    }

    private int Corner(SolidCorner corner) => _corners.TryGetValue(corner, out int known) ? known : _corners[corner] = Add($"VERTEX_POINT('',#{Point(At(corner))})");

    private int Place(Vec3 at, Vec3 axis, Vec3 first, int digits = Digits) => Add($"AXIS2_PLACEMENT_3D('',#{Point(at, digits)},#{Direction(axis)},#{Direction(first)})");

    private int Point(Vec3 p, int digits = Digits) => _points.TryGetValue((p, digits), out int known) ? known
        : _points[(p, digits)] = Add($"CARTESIAN_POINT('',({Number(p.X, digits)},{Number(p.Y, digits)},{Number(p.Z, digits)}))");

    private int Direction(Vec3 d) => _directions.TryGetValue(d, out int known) ? known
        : _directions[d] = Add($"DIRECTION('',({Number(d.X, 15)},{Number(d.Y, 15)},{Number(d.Z, 15)}))");

    private int Add(string entity)
    {
        _to.WriteLine(string.Create(CultureInfo.InvariantCulture, $"#{++_last}={entity};"));
        return _last;
    }

    private static string List(IReadOnlyList<int> numbers) => string.Join(',', numbers.Select(n => $"#{n}"));

    private const int Digits = 12;

    private static string Number(double value, int digits = Digits)
    {
        string text = value.ToString($"F{digits}", CultureInfo.InvariantCulture).TrimEnd('0');
        return text == "-0." ? "0." : text;
    }

    /// <summary>As STEP has text: only plain letters, others by their number, quotes twice.</summary>
    private static string Text(string text)
    {
        var to = new StringBuilder();
        foreach (var rune in text.EnumerateRunes())
        {
            if (rune.Value is '\'' or '\\') to.Append((char)rune.Value).Append((char)rune.Value);
            else if (rune.Value is >= 32 and < 127) to.Append((char)rune.Value);
            else if (rune.Value >= 32) to.Append(CultureInfo.InvariantCulture, $"\\X4\\{rune.Value:X8}\\X0\\");
        }
        return to.ToString();
    }
}
