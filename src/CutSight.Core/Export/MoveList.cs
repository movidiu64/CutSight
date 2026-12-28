using System.Globalization;
using System.Text;
using System.Text.Json;
using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Export;

/// <summary>
/// The moves of a program as text, CSV or JSON, for comparing: as they were interpreted, with arcs still arcs (centre
/// and plane), before the viewer cuts them into short lines. Lengths in mm, feeds in mm/min, lines one-based as in the editor;
/// X of a lathe is a radius. With a rotary table the points are on the part, and A tells how far it is turned.
/// </summary>
public static class MoveList
{
    /// <summary>The paths of a program: as programmed; of the tool centre, when compensation changed it; of the wire on the other face, when it leans.</summary>
    public static IEnumerable<(string Name, IReadOnlyList<Move> Moves)> Paths(Toolpath path)
    {
        yield return ("programmed", path.ProgrammedMoves);
        if (!ReferenceEquals(path.Moves, path.ProgrammedMoves) && !path.Moves.SequenceEqual(path.ProgrammedMoves))
            yield return ("centre", path.Moves);
        if (path.TaperPath is { } other)
            yield return ("other-face", other);
    }

    /// <summary>One move in a line that people can read: <c>12 G2 (0, 0, -1) -> (10, 0, -1) centre (5, 0, -1) XY F200 S1000 T1</c>.</summary>
    public static string Text(Move m)
    {
        string arc = m.IsArc ? $" centre {Point(m.Center)} {m.Plane}" : "";
        string other = m.Other is { } o
            ? $" other face {Code(o.Kind)} {Point(o.Start)} -> {Point(o.End)}{(o.Kind is MoveKind.ArcClockwise or MoveKind.ArcCounterClockwise ? $" centre {Point(o.Center)}" : "")}"
            : m.Taper != 0 ? $" taper {N(m.Taper)}" : "";
        return $"{m.Line + 1,5} {Code(m.Kind)} {Point(m.Start)} -> {Point(m.End)}{arc}{other}"
            + (m.IsRapid ? "" : $" F{N(m.Feed)}") + (m.SpindleSpeed == 0 ? "" : $" S{N(m.SpindleSpeed)}") + Turning(m) + $" T{m.Tool}"
            + (m.Compensation == CutterCompensation.Off ? "" : $" {m.Compensation} r{N(m.CompensationRadius)}")
            + (m.IsCorner ? $" {m.Source}" : "") + (m.NotCutting ? " not cutting" : "") + (m.Driven is { } driven ? $" driven {(driven.Radial ? "radial" : "axial")} C{N(driven.StartC)}{(driven.EndC == driven.StartC ? "" : $"..{N(driven.EndC)}")}" : m.Rotary is { } rotary ? $" A{N(rotary.StartA)}{(rotary.EndA == rotary.StartA ? "" : $"..{N(rotary.EndA)}")}" : m.Axes is { } axes ? Angles(axes) : m.Frame is null ? "" : " tilted")
            + (m.Second is { } side ? $" second side from Z{N(side.Zero)}{(side.Mirrored ? " mirrored" : "")}" : "") + (m.Carried ? " part moves" : m.Slides > 0 ? $" second spindle goes {N(m.Slides)}" : "");
    }

    /// <summary>Where the rotary axes of a mill with five axes are: <c>B30 C0..90</c>.</summary>
    private static string Angles(AxesMotion m) => string.Concat(m.Axes.All.Reverse().Select(a =>
        (From: m.Axes.AngleOf(a.Letter, m.Start), To: m.Axes.AngleOf(a.Letter, m.End), a.Letter)).Select(a => $" {a.Letter}{N(a.From)}{(a.From == a.To ? "" : $"..{N(a.To)}")}"));

    /// <summary>What a lathe has besides: <c>G96 V200 max 2500</c>, <c>f0.25</c> per turn, <c>lead 1.5</c>, <c>tip 3</c>.</summary>
    private static string Turning(Move m) => m.Turning is not { } t ? ""
        : (t.SurfaceSpeed == 0 ? "" : $" G96 V{N(t.SurfaceSpeed)}" + (t.MaxSpeed is double most ? $" max {N(most)}" : ""))
            + (t.IsThread ? $" lead {N(t.Lead)}" + (t.LeadChange == 0 ? "" : $" change {N(t.LeadChange)}") + (t.StartAngle == 0 ? "" : $" from {N(t.StartAngle)}°") : t.FeedPerTurn == 0 || m.IsRapid ? "" : $" f{N(t.FeedPerTurn)}") + (t.Tip is int tip ? $" tip {tip}" : "");

    private static readonly string[] LatheColumns = ["surface_speed", "max_speed", "feed_per_turn", "lead", "tip", "driven", "c0", "c1"];

    private static readonly string[] RotaryColumns = ["a0", "a1"];

    /// <summary>Of a lathe with a second spindle: the zero of the second side where a move is on it, and whether it is mirrored.</summary>
    private static readonly string[] SecondColumns = ["second_zero", "second_mirrored"];

    private static readonly string[] Columns =
    [
        "path", "line", "motion", "x0", "y0", "z0", "x1", "y1", "z1", "cx", "cy", "cz", "plane", "feed", "speed", "tool",
        "compensation", "radius", "source", "cutting", "taper", "tilted",
    ];

    /// <summary>All paths, one move in a row, with commas and points whatever the language of the system. The centre is empty for straight moves.</summary>
    public static void WriteCsv(TextWriter writer, Toolpath path)
    {
        var axes = path.Moves.FirstOrDefault(m => m.Axes is not null)?.Axes?.Axes.All.Reverse().Select(a => a.Letter).ToArray() ?? [];
        bool rotary = path.Moves.Any(m => m.Rotary is not null), second = path.Stages.Count > 0;
        writer.WriteLine(string.Join(',', path.IsTurning ? [.. Columns, .. LatheColumns, .. second ? SecondColumns : []] : rotary ? [.. Columns, .. RotaryColumns] : [.. Columns, .. axes.SelectMany(a => new[] { $"{char.ToLowerInvariant(a)}0", $"{char.ToLowerInvariant(a)}1" })]));
        foreach (var (name, moves) in Paths(path))
        {
            foreach (var m in moves)
            {
                string[] centre = m.IsArc ? [N(m.Center.X, 6), N(m.Center.Y, 6), N(m.Center.Z, 6)] : ["", "", ""];
                writer.WriteLine(string.Join(',', [name, $"{m.Line + 1}", Code(m.Kind), N(m.Start.X, 6), N(m.Start.Y, 6), N(m.Start.Z, 6),
                    N(m.End.X, 6), N(m.End.Y, 6), N(m.End.Z, 6), .. centre, $"{m.Plane}", N(m.Feed, 6), N(m.SpindleSpeed, 6), $"{m.Tool}",
                    $"{m.Compensation}", N(m.CompensationRadius, 6), $"{m.Source}", m.NotCutting ? "no" : "yes", N(m.Taper, 6), m.Frame is null || m.Driven is not null || m.Rotary is not null || m.Axes is not null ? "no" : "yes",
                    .. path.IsTurning ? [N(m.Turning?.SurfaceSpeed ?? 0, 6), m.Turning?.MaxSpeed is double most ? N(most, 6) : "", N(m.Turning?.FeedPerTurn ?? 0, 6), N(m.Turning?.Lead ?? 0, 6), $"{m.Turning?.Tip}",
                        m.Driven is not { } driven ? "" : driven.Radial ? "radial" : "axial", m.Driven is { } from ? N(from.StartC, 6) : "", m.Driven is { } to ? N(to.EndC, 6) : "", .. second ? new[] { m.Second is { } side ? N(side.Zero, 6) : "", m.Second is null ? "" : m.Second.Mirrored ? "yes" : "no" } : []] : rotary ? new[] { N(m.Rotary?.StartA ?? 0, 6), N(m.Rotary?.EndA ?? 0, 6) }
                        : axes.SelectMany(a => m.Axes is { } at ? new[] { N(at.Axes.AngleOf(a, at.Start), 6), N(at.Axes.AngleOf(a, at.End), 6) } : ["0", "0"])]));
            }
        }
    }

    /// <summary>The control, the messages and all paths, a move in a line.</summary>
    /// <param name="messages">All that was found, where more was checked than the reading of the program; else only what that says.</param>
    /// <param name="done">What was checked, in words, and what was not: no message is not the same as checked.</param>
    public static void WriteJson(Stream stream, Toolpath path, IReadOnlyList<Diagnostic>? messages = null, (IReadOnlyList<string> Checked, IReadOnlyList<string> NotChecked)? done = null)
    {
        // Moves one in a line: a file that can be read and compared, and still JSON.
        void Raw(string text) => stream.Write(Encoding.UTF8.GetBytes(text));
        void Lines<T>(IReadOnlyList<T> items, Action<Utf8JsonWriter, T> write)
        {
            for (int i = 0; i < items.Count; i++)
            {
                Raw(i == 0 ? "\n    " : ",\n    ");
                using var json = new Utf8JsonWriter(stream);
                json.WriteStartObject();
                write(json, items[i]);
                json.WriteEndObject();
            }
            Raw(items.Count == 0 ? "]" : "\n  ]");
        }

        Raw($"{{\n  \"control\": {JsonSerializer.Serialize(path.Dialect.Name)},\n  \"machine\": \"{(path.IsWireEdm ? "wire" : path.IsTurning ? "lathe" : "mill")}\",\n  \"inch\": {(path.InchUnits ? "true" : "false")},\n  \"messages\": [");
        Lines(messages ?? path.Diagnostics, (json, d) =>
        {
            json.WriteNumber("line", d.Line + 1);
            json.WriteString("severity", d.Severity.ToString());
            json.WriteString("kind", d.Kind.ToString());
            json.WriteString("text", d.Message);
        });
        if (done is var (looked, left))
            Raw($",\n  \"checked\": {JsonSerializer.Serialize(looked)},\n  \"notChecked\": {JsonSerializer.Serialize(left)}");
        foreach (var (name, moves) in Paths(path))
        {
            Raw($",\n  \"{name}\": [");
            Lines(moves, (json, m) =>
            {
                json.WriteNumber("line", m.Line + 1);
                json.WriteString("motion", Code(m.Kind));
                At("start", m.Start);
                At("end", m.End);
                if (m.IsArc)
                {
                    At("centre", m.Center);
                    json.WriteString("plane", m.Plane.ToString());
                }
                json.WriteNumber("feed", Rounded(m.Feed, 6));
                json.WriteNumber("speed", Rounded(m.SpindleSpeed, 6));
                json.WriteNumber("tool", m.Tool);
                if (m.Turning is { } t)
                {
                    if (t.SurfaceSpeed != 0)
                        json.WriteNumber("surfaceSpeed", Rounded(t.SurfaceSpeed, 6));
                    if (t is { SurfaceSpeed: not 0, MaxSpeed: double most })
                        json.WriteNumber("maxSpeed", Rounded(most, 6));
                    if (t.IsThread)
                    {
                        json.WriteNumber("lead", Rounded(t.Lead, 6));
                        if (t.LeadChange != 0)
                            json.WriteNumber("leadChange", Rounded(t.LeadChange, 6));
                        if (t.StartAngle != 0)
                            json.WriteNumber("startAngle", Rounded(t.StartAngle, 6));
                    }
                    else if (t.FeedPerTurn != 0)
                        json.WriteNumber("feedPerTurn", Rounded(t.FeedPerTurn, 6));
                    if (t.Tip is int tip)
                        json.WriteNumber("tip", tip);
                }
                if (m.Compensation != CutterCompensation.Off)
                {
                    json.WriteString("compensation", m.Compensation.ToString());
                    json.WriteNumber("radius", Rounded(m.CompensationRadius, 6));
                }
                if (m.Source != MoveSource.Program)
                    json.WriteString("source", m.Source.ToString());
                if (m.NotCutting)
                    json.WriteBoolean("cutting", false);
                if (m.Taper != 0)
                    json.WriteNumber("taper", Rounded(m.Taper, 6));
                if (m.Driven is { } driven)
                {
                    json.WriteString("driven", driven.Radial ? "radial" : "axial");
                    json.WriteNumber("startC", Rounded(driven.StartC, 6));
                    json.WriteNumber("endC", Rounded(driven.EndC, 6));
                }
                else if (m.Rotary is { } table)
                {
                    json.WriteNumber("startA", Rounded(table.StartA, 6));
                    json.WriteNumber("endA", Rounded(table.EndA, 6));
                }
                else if (m.Axes is { } axes)
                {
                    foreach (var axis in axes.Axes.All.Reverse())
                    {
                        json.WriteNumber($"start{axis.Letter}", Rounded(axes.Axes.AngleOf(axis.Letter, axes.Start), 6));
                        json.WriteNumber($"end{axis.Letter}", Rounded(axes.Axes.AngleOf(axis.Letter, axes.End), 6));
                    }
                }
                else if (m.Frame is not null)
                    json.WriteBoolean("tilted", true);
                if (m.Second is { } side)
                {
                    json.WriteNumber("secondZero", Rounded(side.Zero, 6));
                    json.WriteBoolean("secondMirrored", side.Mirrored);
                }
                if (m.Carried)
                    json.WriteBoolean("partMoves", true);
                else if (m.Slides > 0)
                    json.WriteNumber("secondSpindleGoes", Rounded(m.Slides, 6));
                if (m.Other is { } o)
                {
                    json.WriteStartObject("otherFace");
                    json.WriteString("motion", Code(o.Kind));
                    At("start", o.Start);
                    At("end", o.End);
                    if (o.Kind is MoveKind.ArcClockwise or MoveKind.ArcCounterClockwise)
                        At("centre", o.Center);
                    json.WriteEndObject();
                }

                void At(string property, Vec3 p)
                {
                    json.WriteStartArray(property);
                    json.WriteNumberValue(Rounded(p.X, 6));
                    json.WriteNumberValue(Rounded(p.Y, 6));
                    json.WriteNumberValue(Rounded(p.Z, 6));
                    json.WriteEndArray();
                }
            });
        }
        Raw("\n}\n");
    }

    private static string Code(MoveKind kind) => kind switch
    {
        MoveKind.Rapid => "G0",
        MoveKind.Linear => "G1",
        MoveKind.ArcClockwise => "G2",
        _ => "G3",
    };

    private static string Point(Vec3 p) => $"({N(p.X)}, {N(p.Y)}, {N(p.Z)})";

    private static string N(double v, int digits = 4) => Rounded(v, digits).ToString("0.######", CultureInfo.InvariantCulture);

    /// <summary>Rounded, and never -0.</summary>
    private static double Rounded(double v, int digits) => Math.Round(v, digits) + 0.0;
}
