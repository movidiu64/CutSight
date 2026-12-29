using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Parts;
using CutSight.Core.Toolpaths;
using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;

namespace CutSight.Desktop.Rendering;

/// <summary>Where the tool hits: red along the path, the piece of the fixture and the part of the tool; amber for what only may hit.</summary>
internal sealed partial class ToolpathRenderer
{
    public static readonly Rgb HitColour = new(1.00f, 0.16f, 0.16f);
    public static readonly Rgb MayHitColour = new(1.00f, 0.72f, 0.10f);

    private readonly LineBuffer _contactLines = new();
    private ILookup<int, (Contact Contact, bool Sure)> _contacts = NoContacts;
    private Toolpath? _contactsOf;

    private static readonly ILookup<int, (Contact Contact, bool Sure)> NoContacts = Array.Empty<(Contact Contact, bool Sure)>().ToLookup(c => 0);

    /// <summary>The stretches of a toolpath along which the tool hits; not sure: with a length that is only assumed, or only if the rapids are not straight.</summary>
    public void SetContacts(Toolpath toolpath, IEnumerable<(Contact Contact, bool Sure)> contacts)
    {
        _contactsOf = toolpath;
        _contacts = contacts.ToLookup(c => c.Contact.MoveIndex);
        BuildContacts(toolpath);
        BuildColours(toolpath); // the legend
    }

    /// <summary>What of the tool hits at a place of the run; null when it is clear.</summary>
    public (ToolPart Part, bool Sure)? ContactAt(int moveIndex, double fraction)
    {
        (ToolPart Part, bool Sure)? at = null;
        foreach (var (contact, sure) in _contacts[moveIndex])
        {
            if (!contact.IfEachAxis && fraction >= contact.From - 1e-9 && fraction <= contact.To + 1e-9 && (at is null || sure && !at.Value.Sure))
                at = (contact.Part, sure);
        }
        return at;
    }

    private void BuildContacts(Toolpath toolpath)
    {
        _contactLines.Clear();
        if (_contacts.Count == 0)
            return;
        var hidden = HiddenMask(toolpath, programmed: false);
        foreach (var (contact, sure) in _contacts.SelectMany(c => c).OrderBy(c => c.Sure)) // the sure ones over the others
        {
            if (hidden[contact.MoveIndex])
                continue;
            var colour = sure ? HitColour : MayHitColour;
            if (contact.Way is { } way)
            {
                Add(way, colour, dashed: true);
                continue;
            }
            var move = toolpath.Moves[contact.MoveIndex];
            Add(Stretch(move, contact), colour);
            // The contour of the program beside it, where it is what the lines show.
            if (Mode == PathMode.Programmed && !move.IsCorner && move.Compensation != CutterCompensation.Off
                && !move.IsRapid && move.ProgramIndex < toolpath.ProgrammedMoves.Count)
                Add(Stretch(toolpath.ProgrammedMoves[move.ProgramIndex], contact), colour);
        }

        void Add(IReadOnlyList<Vec3> points, Rgb colour, bool dashed = false)
        {
            float distance = 0;
            for (int i = 1; i < points.Count; i++)
            {
                var (a, b) = (ToLocal(points[i - 1]), ToLocal(points[i]));
                float next = distance + (b - a).Length;
                _contactLines.AddLine(a, b, colour, distance, next, dashed);
                distance = next;
            }
        }

        static IReadOnlyList<Vec3> Stretch(Move move, Contact contact)
        {
            int pieces = move.IsArc ? Math.Clamp(ArcMath.SegmentCount(move, 0.01), 1, 200) : 1;
            return [.. Enumerable.Range(0, pieces + 1).Select(k => ToolpathTimeline.PointAt(move, contact.From + (contact.To - contact.From) * k / pieces))];
        }
    }

    private void DrawContacts(Matrix4 viewProjection) => DrawWide(viewProjection, _contactLines, through: 0.5f); // a clamp hides the path inside it

    /// <summary>Three pixels wide; also through what is in front of it, but fainter there.</summary>
    private void DrawWide(Matrix4 viewProjection, LineBuffer lines, float through)
    {
        if (lines.VertexCount == 0)
            return;
        var viewport = new int[4];
        GL.GetInteger(GetPName.Viewport, viewport);
        float pixel = Math.Max(1f, viewport[3] / 900f); // wider on a screen with small pixels
        float x = 2f * pixel / Math.Max(viewport[2], 1), y = 2f * pixel / Math.Max(viewport[3], 1);
        GL.Disable(EnableCap.DepthTest);
        _shader!.Set("uAlpha", through);
        Draw();
        GL.Enable(EnableCap.DepthTest);
        _shader.Set("uAlpha", 1f);
        Draw();
        _shader.Set("uMvp", viewProjection);

        void Draw()
        {
            foreach (var (dx, dy) in new[] { (0f, 0f), (x, 0f), (-x, 0f), (0f, y), (0f, -y) })
            {
                _shader!.Set("uMvp", viewProjection * Matrix4.CreateTranslation(dx, dy, 0));
                lines.Draw(PrimitiveType.Lines);
            }
        }
    }
}
