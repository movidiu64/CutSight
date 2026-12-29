using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Parts;
using CutSight.Core.Toolpaths;
using CutSight.Core.Wire;
using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;

namespace CutSight.Desktop.Rendering;

/// <summary>Which path is drawn as lines.</summary>
internal enum PathMode
{
    /// <summary>The path as written in the program; the tool (compensated) runs beside it.</summary>
    Programmed,

    /// <summary>The path of the tool centre, with cutter compensation applied.</summary>
    ToolCentre,
}

/// <summary>Which profile of a tapered wire cut is drawn.</summary>
internal enum WireFaces
{
    Both,
    Upper,
    Lower,
}

/// <summary>What the colour of a path line tells.</summary>
internal enum ColourMode
{
    /// <summary>Rapid, linear feed, arc.</summary>
    Motion,

    /// <summary>The programmed feed rate, one colour per value (rapids grey).</summary>
    Feed,

    /// <summary>The tool in the spindle (rapids grey).</summary>
    Tool,
}

/// <summary>One entry of the colour legend.</summary>
internal sealed partial record LegendEntry(Rgb Colour, string Label, bool Dashed = false);

/// <summary>
/// Draws the toolpath as lines (backplot), the grid, the program origin and the highlighted
/// line. Coordinates are shifted by <see cref="Origin"/> so that float precision holds far
/// from the machine zero.
/// </summary>
internal sealed partial class ToolpathRenderer : IDisposable
{
    /// <summary>Drawn on a light background, for the white theme: the lines are darker then.</summary>
    public bool OnLight { get; set; }

    private static readonly Rgb RapidColor = new(1.00f, 0.55f, 0.20f);
    private static readonly Rgb LinearColor = new(0.35f, 0.75f, 1.00f);
    private static readonly Rgb ArcColor = new(0.45f, 0.90f, 0.55f);
    private static readonly Rgb ErrorColor = new(1.00f, 0.25f, 0.25f);
    private static readonly Rgb HighlightColor = new(1.00f, 0.92f, 0.20f);
    private static readonly Rgb GhostColor = new(0.31f, 0.76f, 0.97f);
    private static readonly Rgb ContourColor = new(0.78f, 0.80f, 0.86f);
    private static readonly Rgb TaperColor = new(0.72f, 0.56f, 0.95f);
    private static readonly Rgb TaperWireColor = new(0.45f, 0.36f, 0.60f);
    private static readonly Rgb QuietRapidColor = new(0.55f, 0.58f, 0.64f);

    /// <summary>Feed colours from slow to fast: blue, cyan, green, yellow, orange, magenta.</summary>
    private static readonly Rgb[] FeedRamp =
    [
        new(0.25f, 0.45f, 1.00f), new(0.20f, 0.85f, 0.95f), new(0.35f, 0.92f, 0.40f),
        new(0.98f, 0.90f, 0.25f), new(1.00f, 0.55f, 0.15f), new(0.95f, 0.30f, 0.80f),
    ];

    /// <summary>Distinct colours for tools, in order of first use.</summary>
    private static readonly Rgb[] ToolPalette =
    [
        new(0.35f, 0.75f, 1.00f), new(0.45f, 0.90f, 0.55f), new(0.98f, 0.80f, 0.25f), new(0.90f, 0.45f, 0.95f),
        new(0.25f, 0.90f, 0.85f), new(1.00f, 0.55f, 0.55f), new(0.70f, 0.85f, 0.30f), new(0.65f, 0.60f, 1.00f),
        new(1.00f, 0.65f, 0.30f), new(0.85f, 0.85f, 0.90f),
    ];

    private const int MaxFeedSwatches = 12;

    private static readonly Rgb GridColor = new(0.32f, 0.36f, 0.43f);
    private static readonly Rgb GridMajorColor = new(0.42f, 0.47f, 0.55f);

    private const string VertexShader = """
        #version 330 core
        layout(location = 0) in vec3 aPos;
        layout(location = 1) in vec3 aColor;
        layout(location = 2) in float aDist;
        layout(location = 3) in float aDashed;
        uniform mat4 uMvp;
        uniform float uPointSize;
        uniform vec3 uSectionNormal;
        uniform float uSectionLimit;
        out float vSection;
        out vec3 vColor;
        out float vDist;
        out float vDashed;
        void main()
        {
            // OpenTK matrices are row-major and uploaded untransposed, so GLSL sees their
            // transpose: multiply the matrix on the left.
            gl_Position = uMvp * vec4(aPos, 1.0);
            vSection = dot(aPos, uSectionNormal) - uSectionLimit;
            gl_PointSize = uPointSize;
            vColor = aColor;
            vDist = aDist;
            vDashed = aDashed;
        }
        """;

    private const string FragmentShader = """
        #version 330 core
        in float vSection;
        in vec3 vColor;
        in float vDist;
        in float vDashed;
        uniform float uDash;
        uniform float uAlpha;
        uniform float uOnLight; // 1: the colours for a light background, 2: what is picked out there, in place of the yellow
        out vec4 fragColor;
        """ + "\n" + PaperColours.Shader + "\n" + """
        void main()
        {
            if (vSection > 0.001) discard; // 1 um: the section face itself lies on the plane
            if (vDashed > 0.5 && mod(vDist / uDash, 2.0) > 1.0)
                discard;
            fragColor = vec4(uOnLight > 1.5 ? vec3(0.05, 0.08, 0.16) : uOnLight > 0.5 ? onLight(vColor) : vColor, uAlpha);
        }
        """;

    private const string MeshVertexShader = """
        #version 330 core
        layout(location = 0) in vec3 aPos;
        layout(location = 1) in vec3 aNormal;
        layout(location = 2) in vec3 aColor;
        uniform mat4 uMvp;
        uniform vec3 uOffset;
        uniform vec3 uTurnX; // the mesh's axes: turned for a tool in a tilted plane
        uniform vec3 uTurnY;
        uniform vec3 uTurnZ;
        uniform vec3 uSectionNormal;
        uniform float uSectionLimit;
        out float vSection;
        out vec3 vNormal;
        out vec3 vColor;
        void main()
        {
            mat3 turn = mat3(uTurnX, uTurnY, uTurnZ);
            vec3 at = turn * aPos + uOffset;
            gl_Position = uMvp * vec4(at, 1.0);
            vSection = dot(at, uSectionNormal) - uSectionLimit;
            vNormal = turn * aNormal;
            vColor = aColor;
        }
        """;

    private const string MeshFragmentShader = """
        #version 330 core
        in float vSection;
        in vec3 vNormal;
        in vec3 vColor;
        uniform vec3 uLight;
        uniform float uAlpha;
        uniform float uPale; // above 0 on a light background: whiter and with less shade, so that the dark lines are seen on it
        out vec4 fragColor;
        void main()
        {
            if (vSection > 0.001) discard;
            // Headlight, two-sided: faces towards or away from the viewer are both lit.
            float d = abs(dot(normalize(vNormal), uLight));
            float shade = uPale > 0.0 ? 0.5 + 0.5 * d : 0.32 + 0.68 * d;
            fragColor = vec4(mix(vColor, vec3(1.0), uPale) * shade, uAlpha);
        }
        """;

    /// <summary>Opacity of the part of the path the tool has not reached yet during a simulation.</summary>
    private const float AheadAlpha = 0.22f;

    private readonly LineBuffer _path = new();
    private readonly LineBuffer _partial = new();
    private readonly Dictionary<(ToolDefinition, bool, (ToolPart, bool)?), ToolMesh> _toolMeshes = new();
    private IReadOnlyList<Move> _drawn = [];
    private ShaderProgram? _meshShader;
    private int[] _moveFirstVertex = [0];
    private HashSet<int> _errorLines = new();
    private int _simMove = -1;
    private Vector3 _simPosition;
    private PlaneFrame? _simFrame;
    private ToolMesh? _simTool;
    private readonly LineBuffer _contour = new();
    private readonly LineBuffer _grid = new();
    private readonly LineBuffer _axes = new();
    private readonly LineBuffer _highlight = new();
    private readonly LineBuffer _ghost = new();
    private readonly LineBuffer _highlightPoints = new();
    private readonly LineBuffer _measureLines = new();
    private readonly LineBuffer _measurePoints = new();
    private readonly List<Vec3> _measured = new();
    private static readonly Rgb MeasureColour = new(1.00f, 0.40f, 0.85f);
    private static readonly Rgb MeasureGuideColour = new(0.85f, 0.85f, 0.90f);
    private static readonly Rgb MeasureMaterialColour = new(0.30f, 0.90f, 1.00f);
    private ShaderProgram? _shader;
    private PickSegment[] _segments = [];

    /// <summary>Which path the lines show. Takes effect at the next <see cref="SetToolpath"/>.</summary>
    public PathMode Mode { get; set; } = PathMode.Programmed;

    /// <summary>The profiles of a tapered wire cut to draw. Takes effect at the next <see cref="SetToolpath"/>.</summary>
    public WireFaces Faces { get; set; } = WireFaces.Both;

    /// <summary>The program has an upper and a lower profile (a tapered wire cut).</summary>
    public bool HasFaces { get; private set; }

    /// <summary>The path on the face away from the program plane; <see cref="Move.SourceIndex"/> is an index into <see cref="_drawn"/>.</summary>
    private IReadOnlyList<Move> _other = [];
    private ILookup<int, Move> _otherOf = Enumerable.Empty<Move>().ToLookup(m => m.SourceIndex);
    private bool _programIsUpper;

    private bool ShowsProgramFace => !HasFaces || Faces == WireFaces.Both || (Faces == WireFaces.Upper) == _programIsUpper;

    private bool ShowsOtherFace => HasFaces && (Faces == WireFaces.Both || (Faces == WireFaces.Upper) != _programIsUpper);

    private static bool Cuts(Move move) => !move.IsRapid && !move.NotCutting;

    /// <summary>What the line colours tell. Takes effect at the next <see cref="SetToolpath"/>.</summary>
    public ColourMode Colouring { get; set; } = ColourMode.Motion;

    /// <summary>Operations (by <see cref="Operation.Number"/>) whose path is not drawn. Takes effect at the next <see cref="SetToolpath"/>.</summary>
    public HashSet<int> HiddenOperations { get; } = new();

    /// <summary>Stretches of the programmed path (first and last index) that are not drawn: hidden wire passes. Takes effect at the next <see cref="SetToolpath"/>.</summary>
    public List<(int First, int Last)> HiddenStretches { get; } = new();

    /// <summary>The colour a tool gets in <see cref="ColourMode.Tool"/>, also used to mark it in the operations list.</summary>
    public Rgb ToolColour(int tool) => _toolColours.GetValueOrDefault(tool, LinearColor);

    private static readonly Rgb StockColour = new(0.60f, 0.62f, 0.66f);
    private StockMesh? _stockMesh;

    /// <summary>How fine the surface of the stock is that is shown.</summary>
    public int StockTriangles => _stockMesh?.Triangles ?? 0;
    private Heightmap? _stockMap;
    private readonly List<StockMesh> _retiredStock = new();
    private Rgb[] _operationColours = new Rgb[256];

    /// <summary>What was replaced and waits for the next picture to be taken off the graphics card. Nothing is drawn while the window is minimised, so what was never drawn must not wait.</summary>
    internal int Waiting => _retiredStock.Count + _retiredTurned.Count + _retiredFixtures.Count;

    /// <summary>The stock shown now (null when hidden).</summary>
    public Heightmap? StockMap => _stockMap;

    /// <summary>Measured points and sizes (program coordinates): markers, free gaps in pink, material in cyan.</summary>
    public void SetMeasure(IReadOnlyList<Vec3> points, IReadOnlyList<(Vec3 A, Vec3 B, bool Material)> spans)
    {
        _measured.Clear();
        _measured.AddRange(points);
        _measuredSpans.Clear();
        _measuredSpans.AddRange(spans);
        BuildMeasure();
    }

    private readonly List<(Vec3 A, Vec3 B, bool Material)> _measuredSpans = new();

    private void BuildMeasure()
    {
        _measureLines.Clear();
        _measurePoints.Clear();
        foreach (var p in _measured)
        {
            var l = ToLocal(p);
            _measurePoints.AddVertex(l.X, l.Y, l.Z, MeasureColour);
        }
        foreach (var (a, b, material) in _measuredSpans)
        {
            var colour = material ? MeasureMaterialColour : MeasureColour;
            _measureLines.AddLine(ToLocal(a), ToLocal(b), colour);
            var la = ToLocal(a);
            var lb = ToLocal(b);
            _measurePoints.AddVertex(la.X, la.Y, la.Z, colour);
            _measurePoints.AddVertex(lb.X, lb.Y, lb.Z, colour);
        }
        if (_measured.Count >= 2)
            _measureLines.AddLine(ToLocal(_measured[0]), ToLocal(_measured[1]), MeasureGuideColour, 0, (float)Vec3.Distance(_measured[0], _measured[1]), dashed: true);
    }

    /// <summary>
    /// Shows the stock (null hides it). The same heightmap passed again only sends the cells
    /// that changed; another one builds a new mesh at the next frame.
    /// </summary>
    public void SetStock(Heightmap? map)
    {
        if (ReferenceEquals(map, _stockMap))
            return;
        _stockMap = map;
        _faceDirty = true;
        if (_stockMesh is { IsOnCard: true })
            _retiredStock.Add(_stockMesh); // GL objects are freed in Render, where the context is current
        _stockMesh = map is null ? null : new StockMesh(map, Origin, StockColour, _operationColours, Comparison, ComparisonTolerance);
    }

    /// <summary>The part the stock is compared with (null: the stock shows the operations' colours).</summary>
    public StockReference? Comparison { get; private set; }

    public double ComparisonTolerance { get; private set; } = 0.05;

    private FixtureMesh? _fixture;
    private readonly List<FixtureMesh> _retiredFixtures = [];

    /// <summary>The fixture that is drawn; null for none. Of a lathe with a second spindle that of the main one.</summary>
    public StlMesh? Fixture => _fixture?.Mesh;

    private FixtureMesh? _secondFixture;

    /// <summary>The chuck of the second spindle of a lathe where it is drawn on its own; null otherwise.</summary>
    public StlMesh? SecondFixture => _secondFixture?.Mesh;

    /// <summary>A lathe with a second spindle: how far from their first places along Z the main chuck with the bar, the second chuck and the turned part are drawn, mm.</summary>
    public (double Main, double Second, double Part) Places { get; set; }

    /// <summary>Whether the fixture is drawn.</summary>
    public bool ShowFixture { get; set; } = true;

    /// <summary>The lines of the cuts and of the rapids; they count from the next <see cref="SetToolpath"/>.</summary>
    public bool ShowCuts { get; set; } = true;
    public bool ShowRapids { get; set; } = true;

    public bool ShowGrid { get; set; } = true;
    public bool ShowAxes { get; set; } = true;

    /// <summary>The fixture (vise, clamps) to draw, in program coordinates; null for none.</summary>
    /// <param name="struck">Its triangles that the tool runs into, drawn red.</param>
    /// <param name="second">The chuck of a second spindle, when that is drawn on its own, with the same.</param>
    public void SetFixture(StlMesh? fixture, IReadOnlySet<int>? struck = null, StlMesh? second = null, IReadOnlySet<int>? secondStruck = null)
    {
        Set(ref _fixture, fixture, struck);
        Set(ref _secondFixture, second, secondStruck);

        void Set(ref FixtureMesh? shown, StlMesh? mesh, IReadOnlySet<int>? hit)
        {
            if (ReferenceEquals(shown?.Mesh, mesh) && (shown?.Struck ?? 0) == (hit?.Count ?? 0))
                return;
            if (shown is { IsOnCard: true })
                _retiredFixtures.Add(shown); // freed in Render, where the GL context is current
            shown = mesh is null ? null : new FixtureMesh(mesh, hit);
        }
    }

    /// <summary>The stock mesh built again (cells taken out of the map).</summary>
    public void RefreshStock()
    {
        var map = _stockMap;
        SetStock(null);
        SetStock(map);
    }

    public void SetComparison(StockReference? part, double tolerance)
    {
        part?.Allow(tolerance);
        Comparison = part;
        ComparisonTolerance = tolerance;
        var map = _stockMap;
        SetStock(null);
        SetStock(map); // coloured again
    }

    /// <summary>Surfaces cut by an operation are tinted with its tool's colour.</summary>
    private void BuildOperationColours(Toolpath toolpath)
    {
        var colours = new Rgb[256];
        colours[0] = StockColour;
        foreach (var op in toolpath.Operations)
        {
            if (op.Number > 255)
                break;
            var c = ToolColour(op.Tool);
            colours[op.Number] = new Rgb(
                StockColour.R * 0.45f + c.R * 0.55f, StockColour.G * 0.45f + c.G * 0.55f, StockColour.B * 0.45f + c.B * 0.55f);
        }
        if (!colours.AsSpan().SequenceEqual(_operationColours))
            _operationColours = colours;
    }

    /// <summary>The colours in use and what they mean, for the legend.</summary>
    public IReadOnlyList<LegendEntry> Legend { get; private set; } = [];

    private Dictionary<double, Rgb> _feedColours = new();
    private (double Min, double Max) _feedRange;
    private Dictionary<int, Rgb> _toolColours = new();

    /// <summary>Draw the holder above the tool (otherwise cutter and shank only).</summary>
    public bool ShowHolder { get; set; }

    /// <summary>Draw the tool half transparent, so that the path under it stays visible.</summary>
    public bool SeeThroughTool { get; set; } = true;

    /// <summary>Stock opacity, 0.1 (almost clear) to 1 (solid). Below 1 the path and tool inside show through.</summary>
    public float StockOpacity { get; set; } = 1f;

    /// <summary>The move of an index that <see cref="Pick"/> or <see cref="PickNear"/> returned.</summary>
    public Move MoveAt(int pick) => pick < _drawn.Count ? _drawn[pick] : _other[pick - _drawn.Count];

    /// <summary>The move drawn from the program (or of the tool centre) that a picked move belongs to.</summary>
    public int DrawnIndex(int pick) => pick < _drawn.Count ? pick : MoveAt(pick).SourceIndex;

    /// <summary>"upper profile" or "lower profile" for a move on a profile of a tapered wire cut, else null.</summary>
    public LocalText? FaceOf(Move move)
    {
        if (!HasFaces || !Cuts(move) || _other.Count == 0)
            return null;
        bool other = Math.Abs(move.Start.Z - _other[0].Start.Z) < 1e-9;
        return other != _programIsUpper ? "upper profile" : "lower profile";
    }

    /// <summary>Program coordinates of the renderer's local zero.</summary>
    public Vec3 Origin { get; private set; }

    /// <summary>Bounding box in local coordinates (what the camera works with).</summary>
    public (Vector3 Min, Vector3 Max) LocalBounds { get; private set; } = (new Vector3(-50), new Vector3(50));

    public Vector3 ToLocal(Vec3 p) => new((float)(p.X - Origin.X), (float)(p.Y - Origin.Y), (float)(p.Z - Origin.Z));

    public void SetToolpath(Toolpath toolpath, double chordTolerance = 0.005)
    {
        var (bounds, origin) = (toolpath.Bounds, Origin);
        Origin = bounds.IsEmpty ? Vec3.Zero : bounds.Center;
        UpdatePlane();
        _faceDirty = true;

        _errorLines = toolpath.Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => d.Line)
            .ToHashSet();

        _drawn = Mode == PathMode.Programmed ? toolpath.ProgrammedMoves : toolpath.Moves;
        var profiles = WireGeometry.Profiles(toolpath);
        HasFaces = profiles is not null;
        _programIsUpper = profiles?.ProgramIsUpper ?? false;
        var otherFace = profiles is null ? []
            : Mode == PathMode.Programmed ? profiles.Other.Contours.SelectMany(c => c.Moves)
            : (toolpath.TaperPath ?? []).Where(m => Cuts(m) && m.SourceIndex >= 0);
        _other = otherFace.Select((m, i) => m with { Index = i }).ToList();
        _otherOf = _other.ToLookup(m => m.SourceIndex);
        if (!ReferenceEquals(toolpath, _contactsOf))
            (_contacts, _contactsOf) = (NoContacts, null); // they were of another program
        BuildColours(toolpath);
        var colours = _operationColours;
        BuildOperationColours(toolpath);
        // Its surface is a lot of work: made again only for a new origin or other colours, not after every edit.
        bool sameSurface = Origin == origin && ReferenceEquals(_operationColours, colours);
        if (!sameSurface)
            RefreshStock();
        (_moveOperations, _turnedPath) = toolpath.IsTurning ? (MaterialSimulation.OperationOfMoves(toolpath), toolpath) : ([], null);
        if (!sameSurface || _turnedPath is null || Comparison is not null || TurnedComparison is not null)
            MakeTurned();
        _path.Clear();
        _moveFirstVertex = new int[_drawn.Count + 1];
        var segments = new List<PickSegment>(_drawn.Count * 2);
        var hidden = HiddenMask(toolpath, Mode == PathMode.Programmed);
        foreach (var move in _drawn)
        {
            _moveFirstVertex[move.Index] = _path.VertexCount;
            if (hidden[move.Index] || !(move.IsRapid ? ShowRapids : ShowCuts))
                continue;
            if (ShowsProgramFace || !Cuts(move))
                AddMove(move, ColorFor(move), move.Index);
            // The other face with the move it belongs to, so that it is dimmed and hidden with it.
            if (ShowsOtherFace)
            {
                foreach (var other in _otherOf[move.Index])
                    AddMove(other, OtherColour(move), _drawn.Count + other.Index);
            }
        }

        void AddMove(Move move, Rgb color, int pick)
        {
            var points = toolpath.RapidWay(move) ?? ArcMath.Tessellate(move, chordTolerance);
            float distance = 0;
            var a = ToLocal(points[0]);
            for (int i = 1; i < points.Count; i++)
            {
                var b = ToLocal(points[i]);
                float next = distance + (b - a).Length;
                _path.AddLine(a, b, color, distance, next, move.IsRapid);
                segments.Add(new PickSegment(a, b, pick));
                distance = next;
                a = b;
            }
        }
        _segments = segments.ToArray();
        _moveFirstVertex[^1] = _path.VertexCount;
        ClearSimulation();
        BuildContacts(toolpath);

        // Where G41/G42 is active, the other path is drawn faintly: the tool centre next to the
        // programmed path, or the programmed contour next to the tool centre.
        _contour.Clear();
        if (toolpath.HasCompensation && ShowCuts)
        {
            var otherHidden = HiddenMask(toolpath, Mode != PathMode.Programmed);
            var other = Mode == PathMode.Programmed
                ? toolpath.Moves.Where(m => m.Source != MoveSource.Program && !otherHidden[m.Index])
                : toolpath.ProgrammedMoves.Where(m => m.Compensation != CutterCompensation.Off && m.CompensationRadius > 0 && !otherHidden[m.Index]);
            foreach (var move in other)
            {
                if (ShowsProgramFace || !Cuts(move))
                    AddFaint(move);
            }
            if (ShowsOtherFace)
            {
                // The same on the other face of a tapered cut.
                var beside = Mode == PathMode.Programmed
                    ? toolpath.TaperPath ?? []
                    : profiles!.Other.Contours.SelectMany(c => c.Moves);
                foreach (var move in beside)
                {
                    if (Cuts(move) && move.SourceIndex >= 0 && !otherHidden[move.SourceIndex])
                        AddFaint(move);
                }
            }
        }

        void AddFaint(Move move)
        {
            var points = ArcMath.Tessellate(move, chordTolerance);
            for (int i = 1; i < points.Count; i++)
                _contour.AddLine(ToLocal(points[i - 1]), ToLocal(points[i]), ContourColor);
        }

        // Wire taper: the wall's edge between the two faces every so often.
        if (HasFaces && Faces == WireFaces.Both && ShowCuts)
        {
            int walls = 0, step = Math.Max(1, _other.Count / 300);
            foreach (var move in _other)
            {
                if (move.Leans && move.Source is not (MoveSource.CornerArc or MoveSource.Connector)
                    && !hidden[move.SourceIndex] && walls++ % step == 0)
                    _contour.AddLine(ToLocal(_drawn[move.SourceIndex].Start), ToLocal(move.Start), TaperWireColor);
            }
        }

        if (bounds.IsEmpty)
            LocalBounds = (ToLocal(new Vec3(-50, -50, 0)), ToLocal(new Vec3(50, 50, 0)));
        else
            LocalBounds = (ToLocal(bounds.Min), ToLocal(bounds.Max));

        BuildGrid(bounds, toolpath.IsTurning);
        BuildAxes(bounds);
        _highlight.Clear();
        _highlightPoints.Clear();
        _ghost.Clear();
        BuildMeasure(); // the origin may have moved
    }

    /// <summary>For each move of the programmed or tool-centre list: whether its operation or wire pass is hidden.</summary>
    private bool[] HiddenMask(Toolpath toolpath, bool programmed)
    {
        var mask = new bool[programmed ? toolpath.ProgrammedMoves.Count : toolpath.Moves.Count];
        foreach (var op in toolpath.Operations)
        {
            if (!HiddenOperations.Contains(op.Number))
                continue;
            int first = programmed ? op.FirstProgramMove : op.FirstMove;
            int last = programmed ? op.LastProgramMove : op.LastMove;
            for (int i = Math.Max(first, 0); i <= last && i < mask.Length; i++)
                mask[i] = true;
        }
        if (HiddenStretches.Count > 0)
        {
            var stretch = new bool[toolpath.ProgrammedMoves.Count];
            foreach (var (first, last) in HiddenStretches)
            {
                for (int i = Math.Max(first, 0); i <= last && i < stretch.Length; i++)
                    stretch[i] = true;
            }
            for (int i = 0; i < mask.Length; i++)
            {
                int from = programmed ? i : toolpath.Moves[i].ProgramIndex;
                mask[i] |= from < stretch.Length && stretch[from];
            }
        }
        return mask;
    }

    private Rgb ColorFor(Move move)
    {
        if (_errorLines.Contains(move.Line))
            return ErrorColor;
        bool rapid = move.IsRapid || (move.Source is MoveSource.CornerArc or MoveSource.Connector && move.Feed <= 0);
        return Colouring switch
        {
            ColourMode.Feed => rapid ? QuietRapidColor : FeedColour(move.Feed),
            ColourMode.Tool => rapid ? QuietRapidColor : _toolColours.GetValueOrDefault(move.Tool, LinearColor),
            _ => rapid ? RapidColor : move.IsArc ? ArcColor : LinearColor,
        };
    }

    /// <summary>The colour of the other face: its own next to the program plane, the move's when it is drawn alone.</summary>
    private Rgb OtherColour(Move move) => Faces == WireFaces.Both && Colouring == ColourMode.Motion ? TaperColor : ColorFor(move);

    private Rgb FeedColour(double feed)
    {
        if (_feedColours.TryGetValue(feed, out var colour))
            return colour;
        var (min, max) = _feedRange;
        double t = max > min ? (feed - min) / (max - min) : 0;
        return Ramp(t);
    }

    private static Rgb Ramp(double t)
    {
        t = Math.Clamp(t, 0, 1) * (FeedRamp.Length - 1);
        int i = Math.Min((int)t, FeedRamp.Length - 2);
        float f = (float)(t - i);
        var a = FeedRamp[i];
        var b = FeedRamp[i + 1];
        return new Rgb(a.R + (b.R - a.R) * f, a.G + (b.G - a.G) * f, a.B + (b.B - a.B) * f);
    }

    /// <summary>The legend in the language chosen now.</summary>
    public void RefreshLegend(Toolpath toolpath) => BuildColours(toolpath);

    /// <summary>
    /// Feed: up to 12 distinct feeds each get their own step of the ramp, so that two close
    /// feeds still look different; with more, the colour follows the value. Tool: one colour
    /// per tool in order of use.
    /// </summary>
    private void BuildColours(Toolpath toolpath)
    {
        var cutting = _drawn.Where(m => !m.IsRapid && m.Feed > 0).ToList();
        var feeds = cutting.Select(m => m.Feed).Distinct().Order().ToList();
        _feedColours = new();
        _feedRange = feeds.Count > 0 ? (feeds[0], feeds[^1]) : (0, 0);
        if (feeds.Count <= MaxFeedSwatches)
        {
            for (int i = 0; i < feeds.Count; i++)
                _feedColours[feeds[i]] = Ramp(feeds.Count == 1 ? 0 : (double)i / (feeds.Count - 1));
        }

        _toolColours = new();
        foreach (var move in _drawn)
        {
            if (!_toolColours.ContainsKey(move.Tool))
                _toolColours[move.Tool] = ToolPalette[_toolColours.Count % ToolPalette.Length];
        }

        // Feeds and diameters in the program's units, as in the rest of the panel.
        double unit = toolpath.InchUnits ? 1 / 25.4 : 1;
        string Size(double mm) => toolpath.InchUnits
            ? (mm * unit).ToString("0.####", System.Globalization.CultureInfo.InvariantCulture) : FormatNumber(mm);
        var legend = new List<LegendEntry>();
        switch (Colouring)
        {
            case ColourMode.Feed:
                if (feeds.Count <= MaxFeedSwatches)
                    legend.AddRange(feeds.Select(f => new LegendEntry(_feedColours[f], $"F{FormatNumber(f * unit)}")));
                else
                    legend.AddRange(Enumerable.Range(0, 5).Select(i =>
                    {
                        double f = _feedRange.Min + (_feedRange.Max - _feedRange.Min) * i / 4;
                        return new LegendEntry(Ramp(i / 4.0), $"F{FormatNumber(toolpath.InchUnits ? Math.Round(f * unit, 1) : Math.Round(f))}");
                    }));
                legend.Add(new LegendEntry(QuietRapidColor, T("Rapid"), Dashed: true));
                break;
            case ColourMode.Tool:
                foreach (var (number, colour) in _toolColours)
                {
                    var tool = toolpath.Tools.GetValueOrDefault(number);
                    string label = tool is null ? $"T{number}"
                        : tool.Shape == ToolShape.Wire ? T($"{toolpath.WireRegister(number)} kerf {Size(2 * tool.CuttingRadius)}")
                        : tool.Turning is { } insert ? $"T{number} {insert.Describe(toolpath.InchUnits).Local}"
                        : $"T{number} Ø{Size(tool.Diameter)} {tool.ShapeName.Local}";
                    legend.Add(new LegendEntry(colour, label));
                }
                legend.Add(new LegendEntry(QuietRapidColor, T("Rapid"), Dashed: true));
                break;
            default:
                legend.Add(new LegendEntry(RapidColor, T("Rapid"), Dashed: true));
                legend.Add(new LegendEntry(LinearColor, T("Linear")));
                legend.Add(new LegendEntry(ArcColor, T("Arc")));
                if (toolpath.HasCompensation)
                    legend.Add(new LegendEntry(ContourColor, Mode != PathMode.Programmed ? T("Programmed") : toolpath.IsWireEdm ? T("Wire centre") : toolpath.IsTurning ? T("Tool tip") : T("Tool centre")));
                if (HasFaces && Faces == WireFaces.Both)
                    legend.Add(new LegendEntry(TaperColor, _programIsUpper ? T("Lower profile") : T("Upper profile")));
                break;
        }
        if (_errorLines.Count > 0)
            legend.Add(new LegendEntry(ErrorColor, T("Error")));
        var hits = _contacts.SelectMany(c => c).ToList();
        if (hits.Any(c => c.Sure))
            legend.Add(new LegendEntry(HitColour, T("Hits")));
        if (hits.Any(c => !c.Sure))
            legend.Add(new LegendEntry(MayHitColour, T("May hit")));
        Legend = legend;
    }

    private static string FormatNumber(double value) =>
        value.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Shows the tool at a point of the run; the path ahead of it is drawn faintly.</summary>
    public void SetSimulation(Toolpath toolpath, TimelinePosition position)
    {
        _partial.Clear();
        if (position.MoveIndex < 0 || position.MoveIndex >= toolpath.Moves.Count)
        {
            ClearSimulation();
            return;
        }

        var centreMove = toolpath.Moves[position.MoveIndex];
        _simPosition = ToLocal(position.Position);
        _simFrame = toolpath.Moves[position.MoveIndex].Frame;

        // The drawn move the tool is on, and how far along it: the tool-centre move itself, or
        // the programmed move it comes from (all of it once the tool is on an added corner arc).
        Move move;
        double fraction = position.Fraction;
        if (Mode == PathMode.Programmed)
        {
            move = toolpath.ProgrammedMoves[Math.Clamp(centreMove.ProgramIndex, 0, toolpath.ProgrammedMoves.Count - 1)];
            if (centreMove.Source is MoveSource.CornerArc or MoveSource.Connector)
                fraction = 1;
            else if (centreMove.IsRapid)
                fraction = toolpath.PartOfRapid(position.MoveIndex, fraction);
        }
        else
        {
            move = centreMove;
        }
        _simMove = move.Index;

        // The current move up to the tool, on the faces that are drawn.
        if (ShowsProgramFace || !Cuts(move))
            AddPartial(move, ColorFor(move), fraction);
        if (ShowsOtherFace)
        {
            foreach (var part in _otherOf[move.Index].Where(m => !m.IsCorner))
                AddPartial(part, OtherColour(move), fraction);
            // Round the corners after it, which come once the move itself is done.
            var corners = _otherOf[move.Index].Where(m => m.IsCorner).ToList();
            double left = (centreMove.IsCorner ? position.Fraction : position.Fraction >= 1 ? position.Swing : 0) * corners.Sum(m => m.Length);
            foreach (var corner in corners.TakeWhile(_ => left > 0))
            {
                AddPartial(corner, OtherColour(move), Math.Min(left / corner.Length, 1));
                left -= corner.Length;
            }
        }

        void AddPartial(Move part, Rgb color, double fraction)
        {
            if (toolpath.RapidWay(part) is { } way)
            {
                // A rapid with corners, as far as the tool is: the fraction is by length.
                double left = fraction * way.Zip(way.Skip(1), Vec3.Distance).Sum(), done = 0;
                for (int i = 1; i < way.Count && left > 0; i++)
                {
                    double length = Vec3.Distance(way[i - 1], way[i]), now = Math.Min(left, length);
                    _partial.AddLine(ToLocal(way[i - 1]), ToLocal(Vec3.Lerp(way[i - 1], way[i], now / length)), color, (float)done, (float)(done + now), true);
                    done += now;
                    left -= now;
                }
                return;
            }
            int steps = part.IsArc ? Math.Max(2, (int)Math.Ceiling(48 * fraction)) : 1;
            var previous = ToLocal(part.Start);
            float distance = 0;
            for (int i = 1; i <= steps; i++)
            {
                var point = ToLocal(ToolpathTimeline.PointAt(part, fraction * i / steps));
                float next = distance + (point - previous).Length;
                _partial.AddLine(previous, point, color, distance, next, part.IsRapid);
                distance = next;
                previous = point;
            }
        }

        var tool = toolpath.ToolFor(centreMove);

        // A tapered wire leans: drawn as a line through the point in the program plane and the
        // matching point on the other face, from guide to guide, or a little past both faces when the guides are not known.
        var a = position.Position;
        var other = tool.Shape == ToolShape.Wire ? toolpath.OtherEnd(position.MoveIndex, position.Fraction, position.Swing) : null;
        var guides = tool.Shape == ToolShape.Wire ? WireLean.Guides(toolpath, a, other ?? a) : null;
        if (guides is var (lowerGuide, upperGuide))
        {
            AddGuide(lowerGuide);
            AddGuide(upperGuide);
        }
        if (other is Vec3 b
            && toolpath.Wire is { TableToProgram: double tpz, TableToNext: double tnz } && Math.Abs(tnz - tpz) > 1e-9)
        {
            double past = 10 / Math.Abs(tnz - tpz);
            var direction = b - a;
            var top = ToLocal(a - direction * past);
            var bottom = ToLocal(b + direction * past);
            if (guides is var (from, to))
                (top, bottom) = (ToLocal(to), ToLocal(from));
            _partial.AddLine(top, bottom, TaperColor, 0, (bottom - top).Length, false);
            _simTool = null;
            return;
        }

        // The part of it that hits is red; a holder that hits is drawn also when holders are not.
        var hit = ContactAt(position.MoveIndex, position.Fraction);
        bool holder = ShowHolder || hit?.Part == ToolPart.Holder;
        if (!_toolMeshes.TryGetValue((tool, holder, hit), out var mesh))
            _toolMeshes[(tool, holder, hit)] = mesh = new ToolMesh(tool, holder, hit?.Part, hit?.Sure == true ? HitColour : MayHitColour);
        _simTool = mesh;

        // A guide of the wire: a ring round it.
        void AddGuide(Vec3 at)
        {
            const int sides = 24;
            const double radius = 3;
            Vector3 Point(int i) => ToLocal(new Vec3(at.X + radius * Math.Cos(i * Math.Tau / sides), at.Y + radius * Math.Sin(i * Math.Tau / sides), at.Z));
            for (int i = 0; i < sides; i++)
                _partial.AddLine(Point(i), Point(i + 1), TaperColor);
        }
    }

    public void ClearSimulation()
    {
        _simMove = -1;
        _simTool = null;
        _partial.Clear();
    }

    public bool IsSimulating => _simMove >= 0;

    /// <summary>Another path over the one shown: where the program would go after an edit; null clears it.</summary>
    public void SetGhost(Toolpath? path, double chordTolerance = 0.02)
    {
        _ghost.Clear();
        foreach (var move in path?.ProgrammedMoves ?? [])
        {
            var points = path!.RapidWay(move) ?? ArcMath.Tessellate(move, chordTolerance);
            float distance = 0;
            for (int i = 1; i < points.Count; i++)
            {
                var (a, b) = (ToLocal(points[i - 1]), ToLocal(points[i]));
                float next = distance + (b - a).Length;
                _ghost.AddLine(a, b, GhostColor, distance, next, move.IsRapid);
                distance = next;
            }
        }
    }

    /// <summary>The most ends of moves that are marked with a point.</summary>
    private const int MostEnds = 60;

    /// <summary>Highlights the moves produced by one source line; -1 clears.</summary>
    public void SetHighlight(Toolpath toolpath, int line, double chordTolerance = 0.005, int last = -1)
    {
        _highlight.Clear();
        _highlightPoints.Clear();
        if (line < 0)
            return;

        // Bound the walk by the actual moves, even for an out-of-date line range.
        List<int> indexes = last > line
            ? [.. _drawn.Where(m => m.Line >= line && m.Line <= last).Select(m => m.Index)]
            : [.. Mode == PathMode.Programmed ? toolpath.ProgrammedMovesOnLine(line) : toolpath.MovesOnLine(line)];
        // A line that a loop runs hundreds of times would only be a cloud of points.
        bool points = indexes.Count(EndsBlock) <= MostEnds;
        foreach (int index in indexes)
        {
            if (_moveFirstVertex[index] == _moveFirstVertex[index + 1])
                continue;
            if (ShowsProgramFace || !Cuts(_drawn[index]))
                Add(_drawn[index], points && EndsBlock(index));
            if (ShowsOtherFace)
            {
                foreach (var move in _otherOf[index])
                    Add(move, points);
            }
        }

        // A move that turns the rotary axes is cut in many short pieces: only the last one ends where the program says.
        bool EndsBlock(int index) => _drawn[index] is { Axes: null, Rotary: null } || index + 1 >= _drawn.Count || _drawn[index + 1].ProgramIndex != _drawn[index].ProgramIndex;

        void Add(Move move, bool marked)
        {
            var way = toolpath.RapidWay(move) ?? ArcMath.Tessellate(move, chordTolerance);
            for (int i = 1; i < way.Count; i++)
                _highlight.AddLine(ToLocal(way[i - 1]), ToLocal(way[i]), HighlightColor);
            if (!marked)
                return;
            var end = ToLocal(move.End);
            _highlightPoints.AddVertex(end.X, end.Y, end.Z, HighlightColor);
        }
    }

    public void Render(Matrix4 viewProjection, float viewHeight, Vector3 towardsViewer)
    {
        _shader ??= new ShaderProgram(VertexShader, FragmentShader);
        _meshShader ??= new ShaderProgram(MeshVertexShader, MeshFragmentShader);

        var background = OnLight ? PaperColours.Light : PaperColours.Dark;
        GL.ClearColor(background.R, background.G, background.B, 1f);
        GL.Clear(ClearBufferMask.ColorBufferBit | ClearBufferMask.DepthBufferBit | ClearBufferMask.StencilBufferBit);
        GL.Enable(EnableCap.Blend);
        // The picture itself stays opaque: what is behind it in the window would shine through its lines.
        GL.BlendFuncSeparate(BlendingFactorSrc.SrcAlpha, BlendingFactorDest.OneMinusSrcAlpha, BlendingFactorSrc.One, BlendingFactorDest.OneMinusSrcAlpha);
        GL.Enable(EnableCap.ProgramPointSize);

        PrepareSection();
        _meshShader.Use();
        _meshShader.Set("uSectionNormal", _sectionNormal);
        _meshShader.Set("uSectionLimit", _sectionLimit);
        _meshShader.Set("uPale", OnLight ? 0.1f : 0f);
        _shader.Use();
        _shader.Set("uSectionNormal", _sectionNormal);
        _shader.Set("uSectionLimit", _sectionLimit);
        _shader.Set("uMvp", viewProjection);
        _shader.Set("uDash", Math.Max(viewHeight / 90f, 1e-4f));
        _shader.Set("uPointSize", 1f);

        GL.Disable(EnableCap.DepthTest);
        _shader.Set("uOnLight", 0f);
        _shader.Set("uAlpha", OnLight ? 0.22f : 0.55f);
        if (ShowGrid)
            _grid.Draw(PrimitiveType.Lines);
        _shader.Set("uOnLight", OnLight ? 1f : 0f);

        GL.Enable(EnableCap.DepthTest);
        GL.DepthFunc(DepthFunction.Lequal);

        foreach (var retired in _retiredStock)
            retired.Dispose();
        _retiredStock.Clear();
        foreach (var retired in _retiredTurned)
            retired.Dispose();
        _retiredTurned.Clear();
        foreach (var retired in _retiredFixtures)
            retired.Dispose();
        _retiredFixtures.Clear();
        float stockAlpha = Math.Clamp(StockOpacity, 0.1f, 1f);
        bool clearStock = stockAlpha < 0.999f;
        if (!clearStock)
            DrawStock(viewProjection, towardsViewer, 1f);
        DrawFixture(viewProjection, towardsViewer, struck: false);

        _shader.Set("uAlpha", 1f);
        if (ShowAxes)
            _axes.Draw(PrimitiveType.Lines);
        if (_simMove >= 0)
        {
            int done = _moveFirstVertex[_simMove];
            _path.Draw(PrimitiveType.Lines, 0, done);
            _partial.Draw(PrimitiveType.Lines);
            _shader.Set("uAlpha", AheadAlpha);
            _path.Draw(PrimitiveType.Lines, done, int.MaxValue);
            _shader.Set("uAlpha", 1f);
        }
        else
        {
            _path.Draw(PrimitiveType.Lines);
        }
        _shader.Set("uAlpha", 0.45f);
        _contour.Draw(PrimitiveType.Lines);
        _shader.Set("uAlpha", 1f);

        DrawTool(viewProjection, towardsViewer);
        DrawFixture(viewProjection, towardsViewer, struck: true);

        // A clear stock goes last, over the path and tool already drawn.
        if (clearStock)
        {
            // But where a clear tool stands before it, such as one that leans towards the viewer, the tool comes once more.
            bool again = _simTool is not null && SeeThroughTool;
            if (again)
            {
                GL.Enable(EnableCap.StencilTest);
                GL.StencilFunc(StencilFunction.Always, 1, 0xFF);
                GL.StencilOp(StencilOp.Keep, StencilOp.Keep, StencilOp.Replace);
            }
            DrawStock(viewProjection, towardsViewer, stockAlpha);
            if (again)
            {
                GL.StencilFunc(StencilFunction.Equal, 1, 0xFF);
                GL.StencilOp(StencilOp.Keep, StencilOp.Keep, StencilOp.Keep);
                DrawTool(viewProjection, towardsViewer);
                GL.Disable(EnableCap.StencilTest);
            }
        }

        if (_sectionFace.VertexCount > 0)
        {
            _shader.Set("uAlpha", stockAlpha);
            _shader.Set("uOnLight", 0f); // material, not a line
            _sectionFace.Draw(PrimitiveType.Triangles);
            _shader.Set("uOnLight", OnLight ? 1f : 0f);
            _shader.Set("uAlpha", 1f);
        }
        DrawFaces(viewProjection);
        DrawContacts(viewProjection);
        GL.Disable(EnableCap.DepthTest);
        _ghost.Draw(PrimitiveType.Lines);
        _shader.Set("uOnLight", OnLight ? 2f : 0f);
        _highlight.Draw(PrimitiveType.Lines);
        _shader.Set("uPointSize", 9f);
        _highlightPoints.Draw(PrimitiveType.Points);
        _shader.Set("uOnLight", OnLight ? 1f : 0f);
        _shader.Set("uPointSize", 1f);
        _measureLines.Draw(PrimitiveType.Lines);
        _shader.Set("uPointSize", 10f);
        _measurePoints.Draw(PrimitiveType.Points);
    }

    private void DrawTool(Matrix4 viewProjection, Vector3 towardsViewer)
    {
        if (_simTool is null || _meshShader is null || _shader is null)
            return;
        _meshShader.Use();
        _meshShader.Set("uMvp", viewProjection);
        _meshShader.Set("uOffset", _simPosition);
        Turn(_meshShader, _simFrame);
        _meshShader.Set("uLight", towardsViewer.Normalized());
        _meshShader.Set("uAlpha", SeeThroughTool ? 0.55f : 1f);
        if (SeeThroughTool)
            GL.DepthMask(false); // the path behind and under the tool stays visible
        _simTool.Draw();
        GL.DepthMask(true);
        _shader.Use();
    }

    /// <summary>The axes a mesh is drawn along: the part's, or those of the tilted plane the tool stands in.</summary>
    private static void Turn(ShaderProgram shader, PlaneFrame? frame)
    {
        shader.Set("uTurnX", Direction(frame?.X ?? new Vec3(1, 0, 0)));
        shader.Set("uTurnY", Direction(frame?.Y ?? new Vec3(0, 1, 0)));
        shader.Set("uTurnZ", Direction(frame?.Z ?? new Vec3(0, 0, 1)));

        static Vector3 Direction(Vec3 v) => new((float)v.X, (float)v.Y, (float)v.Z);
    }

    /// <summary>The fixture, solid; its pieces that the tool runs into half clear, over the path and the tool inside them.</summary>
    private void DrawFixture(Matrix4 viewProjection, Vector3 towardsViewer, bool struck)
    {
        if (!ShowFixture)
            return;
        DrawFixture(_fixture, Places.Main, viewProjection, towardsViewer, struck);
        DrawFixture(_secondFixture, Places.Second, viewProjection, towardsViewer, struck);
    }

    private void DrawFixture(FixtureMesh? fixture, double place, Matrix4 viewProjection, Vector3 towardsViewer, bool struck)
    {
        if (fixture is null)
            return;
        _meshShader!.Use();
        _meshShader.Set("uMvp", viewProjection);
        _meshShader.Set("uOffset", new Vector3((float)-Origin.X, (float)-Origin.Y, (float)(place - Origin.Z)));
        Turn(_meshShader, null);
        _meshShader.Set("uLight", towardsViewer.Normalized());
        _meshShader.Set("uAlpha", struck ? 0.5f : 1f);
        if (struck)
        {
            // Only their nearest surface, as with a clear stock.
            GL.ColorMask(false, false, false, false);
            fixture.Draw(struck);
            GL.ColorMask(true, true, true, true);
        }
        fixture.Draw(struck);
        _shader!.Use();
    }

    private void DrawStock(Matrix4 viewProjection, Vector3 towardsViewer, float alpha)
    {
        if ((_stockMesh is null && _turnedMesh is null) || _meshShader is null || _shader is null)
            return;
        // Pushed back a little, so that path lines lying on a cut floor stay visible.
        _meshShader.Use();
        _meshShader.Set("uMvp", viewProjection);
        _meshShader.Set("uOffset", Vector3.Zero);
        Turn(_meshShader, null);
        _meshShader.Set("uLight", towardsViewer.Normalized());
        _meshShader.Set("uAlpha", alpha);
        _meshShader.Set("uPale", OnLight ? 0.35f : 0f);
        GL.Enable(EnableCap.PolygonOffsetFill);
        GL.PolygonOffset(1.5f, 2f);
        if (alpha < 1f)
        {
            // Clear: first only the depth of the nearest surface, then its colour blended once,
            // so the faces behind it do not pile up into a darker, muddled block.
            GL.ColorMask(false, false, false, false);
            DrawPart();
            GL.ColorMask(true, true, true, true);
        }
        DrawPart();
        _meshShader.Set("uPale", OnLight ? 0.1f : 0f);
        GL.Disable(EnableCap.PolygonOffsetFill);
        _shader.Use();
    }

    /// <summary>
    /// Index of the move nearest to a point on screen (device-independent pixels, origin top
    /// left), or null if none is within <paramref name="maxDistance"/> pixels.
    /// </summary>
    /// <param name="hides">What lies behind this place, seen in this direction, is hidden by the stock.</param>
    public int? Pick(Matrix4 viewProjection, float x, float y, float width, float height, float maxDistance = 8,
        bool cuttingOnly = false, (Vec3 At, Vec3 Direction)? hides = null)
    {
        var (limit, away) = hides is { } h ? (ToLocal(h.At), new Vector3((float)h.Direction.X, (float)h.Direction.Y, (float)h.Direction.Z)) : default;
        int? best = null;
        float bestDistance = maxDistance;
        foreach (var s in _segments)
        {
            if (cuttingOnly && !Cuts(MoveAt(s.Move)))
                continue;
            var a = s.A;
            var b = s.B;
            if (!ClipSegment(ref a, ref b) ||
                !Project(a, viewProjection, width, height, out var pa) || !Project(b, viewProjection, width, height, out var pb))
                continue;
            float d = DistanceToSegment(new Vector2(x, y), pa, pb);
            if (d <= bestDistance)
            {
                if (hides is not null)
                {
                    var along = pb - pa;
                    float t = along.LengthSquared < 1e-12f ? 0 : Math.Clamp(Vector2.Dot(new Vector2(x, y) - pa, along) / along.LengthSquared, 0, 1);
                    if (Vector3.Dot(a + (b - a) * t - limit, away) > 0)
                        continue;
                }
                bestDistance = d;
                best = s.Move;
            }
        }
        return best;
    }

    /// <summary>
    /// The drawn moves within <paramref name="maxDistance"/> pixels of a point on screen, nearest first,
    /// each once with its distance (the part beyond a section plane is left out).
    /// </summary>
    public List<(int Move, float Distance)> PickNear(Matrix4 viewProjection, float x, float y, float width, float height,
        float maxDistance, bool cuttingOnly)
    {
        var best = new Dictionary<int, float>();
        var mouse = new Vector2(x, y);
        foreach (var s in _segments)
        {
            if (cuttingOnly && !Cuts(MoveAt(s.Move)))
                continue;
            var a = s.A;
            var b = s.B;
            if (!ClipSegment(ref a, ref b) ||
                !Project(a, viewProjection, width, height, out var pa) || !Project(b, viewProjection, width, height, out var pb))
                continue;
            // Cheap reject on the box of the segment on screen before the exact distance.
            if (Math.Min(pa.X, pb.X) - maxDistance > x || Math.Max(pa.X, pb.X) + maxDistance < x
                || Math.Min(pa.Y, pb.Y) - maxDistance > y || Math.Max(pa.Y, pb.Y) + maxDistance < y)
                continue;
            float d = DistanceToSegment(mouse, pa, pb);
            if (d <= maxDistance && (!best.TryGetValue(s.Move, out float known) || d < known))
                best[s.Move] = d;
        }
        return best.Select(kv => (kv.Key, kv.Value)).OrderBy(p => p.Value).ToList();
    }

    public bool IsMoveVisible(int index) => index >= _drawn.Count || _moveFirstVertex[index] != _moveFirstVertex[index + 1];

    internal static bool Project(Vector3 p, Matrix4 viewProjection, float width, float height, out Vector2 screen)
    {
        var clip = new Vector4(p, 1f) * viewProjection;
        if (Math.Abs(clip.W) < 1e-12f)
        {
            screen = default;
            return false;
        }
        float nx = clip.X / clip.W, ny = clip.Y / clip.W;
        screen = new Vector2((nx + 1) * 0.5f * width, (1 - ny) * 0.5f * height);
        return true;
    }

    private static float DistanceToSegment(Vector2 p, Vector2 a, Vector2 b)
    {
        var ab = b - a;
        float lengthSquared = ab.LengthSquared;
        float t = lengthSquared < 1e-12f ? 0 : Math.Clamp(Vector2.Dot(p - a, ab) / lengthSquared, 0, 1);
        return (p - (a + ab * t)).Length;
    }

    /// <param name="turning">On a lathe the grid lies in the plane of the moves, Z and X, with the axis of the part through it.</param>
    private void BuildGrid(Bounds3 bounds, bool turning)
    {
        _grid.Clear();
        if (turning && !bounds.IsEmpty)
            bounds = new Bounds3(new Vec3(bounds.Min.Z, Math.Min(bounds.Min.X, -bounds.Max.X), 0), new Vec3(bounds.Max.Z, bounds.Max.X, 0));
        Vector3 At(double x, double y) => ToLocal(turning ? new Vec3(y, 0, x) : new Vec3(x, y, 0));
        var min = bounds.IsEmpty ? new Vec3(-50, -50, 0) : bounds.Min;
        var max = bounds.IsEmpty ? new Vec3(50, 50, 0) : bounds.Max;
        double size = Math.Max(Math.Max(max.X - min.X, max.Y - min.Y), 10);
        // The grid reaches the program zero too: with a small part far from it the step grows, not the number of lines.
        double reach = Math.Max(Math.Max(Math.Abs(min.X), Math.Abs(max.X)), Math.Max(Math.Abs(min.Y), Math.Abs(max.Y)));
        double step = NiceStep(Math.Max(size / 12, reach / 200));
        double margin = step * 2;
        double x0 = Math.Floor((Math.Min(min.X, 0) - margin) / step) * step;
        double x1 = Math.Ceiling((Math.Max(max.X, 0) + margin) / step) * step;
        double y0 = Math.Floor((Math.Min(min.Y, 0) - margin) / step) * step;
        double y1 = Math.Ceiling((Math.Max(max.Y, 0) + margin) / step) * step;

        for (double x = x0; x <= x1 + step / 2; x += step)
        {
            var color = Math.Abs(Math.IEEERemainder(x, step * 5)) < step / 2 ? GridMajorColor : GridColor;
            _grid.AddLine(At(x, y0), At(x, y1), color);
        }
        for (double y = y0; y <= y1 + step / 2; y += step)
        {
            var color = Math.Abs(Math.IEEERemainder(y, step * 5)) < step / 2 ? GridMajorColor : GridColor;
            _grid.AddLine(At(x0, y), At(x1, y), color);
        }
    }

    private void BuildAxes(Bounds3 bounds)
    {
        _axes.Clear();
        double size = bounds.IsEmpty ? 100 : Math.Max(bounds.Size.X, Math.Max(bounds.Size.Y, bounds.Size.Z));
        double length = Math.Max(size * 0.12, 5);
        var o = ToLocal(Vec3.Zero);
        _axes.AddLine(o, ToLocal(new Vec3(length, 0, 0)), new Rgb(0.95f, 0.30f, 0.30f));
        _axes.AddLine(o, ToLocal(new Vec3(0, length, 0)), new Rgb(0.35f, 0.85f, 0.35f));
        _axes.AddLine(o, ToLocal(new Vec3(0, 0, length)), new Rgb(0.35f, 0.55f, 1.00f));
    }

    /// <summary>1, 2 or 5 × 10^n, the nearest at or above the value.</summary>
    private static double NiceStep(double value)
    {
        double exponent = Math.Pow(10, Math.Floor(Math.Log10(Math.Max(value, 1e-6))));
        double fraction = value / exponent;
        double nice = fraction <= 1 ? 1 : fraction <= 2 ? 2 : fraction <= 5 ? 5 : 10;
        return nice * exponent;
    }

    /// <summary>The graphics card has lost all that was sent to it: nothing is taken away there, and the next picture sends it again.</summary>
    public void Forget()
    {
        Graphics.Lost = true;
        try
        {
            Dispose();
        }
        finally
        {
            Graphics.Lost = false;
        }
    }

    /// <summary>Takes everything off the graphics card. A picture asked for after this sends it again.</summary>
    public void Dispose()
    {
        _sectionFace.Dispose();
        _path.Dispose();
        _partial.Dispose();
        _contour.Dispose();
        foreach (var mesh in _toolMeshes.Values)
            mesh.Dispose();
        _meshShader?.Dispose();
        _stockMesh?.Dispose();
        _turnedMesh?.Dispose();
        foreach (var retired in _retiredTurned)
            retired.Dispose();
        _restMesh?.Dispose();
        _fixture?.Dispose();
        _secondFixture?.Dispose();
        foreach (var retired in _retiredFixtures)
            retired.Dispose();
        foreach (var retired in _retiredStock)
            retired.Dispose();
        _grid.Dispose();
        _axes.Dispose();
        _highlight.Dispose();
        _ghost.Dispose();
        _highlightPoints.Dispose();
        _measureLines.Dispose();
        _measurePoints.Dispose();
        _contactLines.Dispose();
        foreach (var lines in new[] { _pickedFaces, _pickedOutline, _hoverFace, _hoverOutline })
            lines.Dispose();
        _shader?.Dispose();
        (_shader, _meshShader) = (null, null);
        _retiredTurned.Clear();
        _retiredFixtures.Clear();
        _retiredStock.Clear();
    }

    private readonly record struct PickSegment(Vector3 A, Vector3 B, int Move);
}
