using System.Text;
using CutSight.Core.Languages;
using CutSight.Core.Machining;
using CutSight.Core.Parts;
using CutSight.Core.Solids;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Export;

/// <summary>What the stock can be written as.</summary>
public enum StockFormat
{
    Step,
    Iges,
    Stl,
    ThreeMf,
    Obj,
}

/// <summary>Why the stock could not be written.</summary>
public sealed class StockExportException(LocalText text) : Exception(text.English), IHasText
{
    public LocalText Text => text;
}

/// <summary>What was written.</summary>
/// <param name="Faces">Of a solid; 0 for triangles.</param>
/// <param name="Triangles">Of a format that has only these.</param>
/// <param name="Notes">What of the stock is only nearly so in the file, or not at all.</param>
public sealed record StockExportResult(int Bodies, int Faces, int Triangles, IReadOnlyList<LocalText> Notes);

/// <summary>
/// The stock as it is left, for other programs. STEP and IGES get solids with real faces, found again on the stock; the other formats get
/// triangles. All of it is worked out only when asked for, beside the simulation.
/// </summary>
public static class StockExport
{
    /// <summary>How far triangles may be from the surface, mm.</summary>
    private const double Within = 0.004;

    /// <summary>The format that the ending of a file name says; null for another one.</summary>
    public static StockFormat? FormatOf(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".step" or ".stp" => StockFormat.Step,
        ".igs" or ".iges" => StockFormat.Iges,
        ".stl" => StockFormat.Stl,
        ".3mf" => StockFormat.ThreeMf,
        ".obj" => StockFormat.Obj,
        _ => null,
    };

    /// <summary>Of a milled part, or one cut by wire.</summary>
    /// <param name="probe">The stock as it is at the moment that is written; nobody else may cut it meanwhile.</param>
    /// <param name="name">Of the part, as CAD shows it.</param>
    /// <param name="progress">From 0 to 1.</param>
    public static StockExportResult Write(Stream to, StockFormat format, StockProbe probe, string name, Action<double>? progress, CancellationToken cancel)
    {
        var stock = new StockFaces(probe);
        var faces = new SolidFaces(stock, p => progress?.Invoke(0.7 * p), cancel);
        if (faces.Mesh.Count == 0)
            throw Nothing();
        if (format is StockFormat.Step or StockFormat.Iges)
            return Solid(to, format, SolidBuilder.Build(faces, stock, cancel), name, [], progress, cancel);
        var triangles = SolidBuilder.Triangles(faces, stock, Within, cancel);
        progress?.Invoke(0.95);
        return Mesh(to, format, triangles, name, []);
    }

    /// <summary>Of a turned part, cut as far as a move and a fraction of it.</summary>
    public static StockExportResult Write(Stream to, StockFormat format, Toolpath path, StockBox bar, int move, double fraction, string name, Action<double>? progress, CancellationToken cancel)
    {
        var outline = TurnedOutline.Of(path, bar, move, fraction, cancel);
        if (outline.Count == 0)
            throw Nothing();
        progress?.Invoke(0.7);
        // What driven tools take is not round.
        var notes = new List<LocalText>();
        if (path.Moves.Take(fraction > 0 ? move + 1 : move).Any(m => m.Driven is not null && !m.NotCutting && !m.IsRapid))
            notes.Add("What the driven tools cut is not in the file: only the turned shape is.");
        return format is StockFormat.Step or StockFormat.Iges ? Solid(to, format, TurnedSolid.Of(outline), name, notes, progress, cancel)
            : Mesh(to, format, TurnedSolid.Triangles(outline, Within), name, notes);
    }

    private static StockExportException Nothing() => new("There is no material left to export.");

    private static StockExportResult Solid(Stream to, StockFormat format, SolidShape shape, string name, List<LocalText> notes, Action<double>? progress, CancellationToken cancel)
    {
        if (shape.Bodies.Count == 0)
            throw Nothing();
        // A file that CAD would open as loose surfaces is of no use, and nobody would be told.
        if (!SolidCheck.IsClosed(shape))
            throw new StockExportException("No closed solid could be made of this stock. Export it as STL or 3MF.");
        progress?.Invoke(0.9);
        if (shape.Facets > 0)
            notes.Add($"Freely curved surfaces are written as {shape.Facets} small flat faces, about {shape.FacetsWithin:0.###} mm from the real ones.");
        if (format == StockFormat.Step)
            Step(to);
        else
            Iges();
        return new(shape.Bodies.Count, shape.Faces.Count(), 0, notes);

        void Step(Stream stream)
        {
            using var writer = new StreamWriter(stream, Encoding.ASCII, 1 << 16, leaveOpen: true);
            StepWriter.Write(writer, shape, name, DateTime.Now);
        }

        // Through solidcore, from the same solid.
        void Iges()
        {
            string own = Path.Combine(Path.GetTempPath(), $"cutsight-{Guid.NewGuid():N}");
            try
            {
                using (var step = File.Create(own + ".step"))
                    Step(step);
                if (StepFile.ToIges(own + ".step", own + ".igs", cancel) > 0)
                    throw new StockExportException("Not all faces of this stock could be written as IGES. Export it as STEP.");
                using var iges = File.OpenRead(own + ".igs");
                iges.CopyTo(to);
            }
            finally
            {
                File.Delete(own + ".step");
                File.Delete(own + ".igs");
            }
        }
    }

    private static StockExportResult Mesh(Stream to, StockFormat format, SolidTriangles mesh, string name, List<LocalText> notes)
    {
        switch (format)
        {
            case StockFormat.Stl:
                MeshWriter.Stl(to, mesh);
                break;
            case StockFormat.ThreeMf:
                MeshWriter.ThreeMf(to, mesh, name);
                break;
            default:
                using (var writer = new StreamWriter(to, new UTF8Encoding(false), 1 << 16, leaveOpen: true))
                    MeshWriter.Obj(writer, mesh, name);
                break;
        }
        return new(0, 0, mesh.Triangles.Count, notes);
    }
}
