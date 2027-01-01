using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using CutSight.Core.Export;
using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Solids;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>The cut stock written for other programs: solids that are closed, with the faces and corners of the drawing.</summary>
public partial class StockExportTests
{
    // A pocket X20 to X60, Y20 to Y40, 5 deep, its corners R5; a hole D8 through at X80 Y45.
    private static readonly string[] Plate =
    [
        "(CUTSIGHT STOCK X0 Y0 Z-20 X100 Y60 Z0)", "(CUTSIGHT T1 D10 FL30)", "(CUTSIGHT T2 D8 FL40 DRILL)", "(CUTSIGHT T3 D10 BALL FL30)",
        "G90 G17 G40 G49 G80", "T1 M6", "S1000 M3",
        "G0 X25 Y25 Z5", "G1 Z-5 F100", "X55", "Y35", "X25", "Y30", "X55", "Y25", "X25", "Y35", "G0 Z5",
        "T2 M6", "S1000 M3", "G0 X80 Y45 Z5", "G1 Z-25 F100", "G0 Z5",
    ];

    private const double PlateVolume = 100 * 60 * 20 - (40 * 20 - (4 - Math.PI) * 25) * 5 - Math.PI * 16 * 20;

    private static byte[] Written(StockFormat format, out StockExportResult result, params string[] program) => Written(format, 300, out result, program);

    private static byte[] Written(StockFormat format, int cells, out StockExportResult result, params string[] program)
    {
        var path = Interpreter.Run(string.Join('\n', program));
        var file = new MemoryStream();
        result = path.IsTurning ? StockExport.Write(file, format, path, StockBox.Automatic(path)!, path.Moves.Count, 0, "Part", null, default)
            : StockExport.Write(file, format, StockProbe.ForAll(path, MaterialSimulation.RunAll(path, path.Settings!.Stock!, cells).Result), "Part", null, default);
        return file.ToArray();
    }

    private static string Step(out StockExportResult result, params string[] program)
    {
        string step = Encoding.ASCII.GetString(Written(StockFormat.Step, out result, program));
        // All that is spoken of is there, once.
        string data = step[step.IndexOf("DATA;")..];
        var there = Own().Matches(data).Select(m => m.Groups[1].Value).ToList();
        Assert.Equal(there.Count, there.Distinct().Count());
        Assert.Empty(Spoken().Matches(data).Select(m => m.Groups[1].Value).Except(there));
        return step;
    }

    [GeneratedRegex(@"^#(\d+)=", RegexOptions.Multiline)]
    private static partial Regex Own();

    [GeneratedRegex(@"#(\d+)")]
    private static partial Regex Spoken();

    private static int Count(string step, string what) => Regex.Matches(step, @"\b" + what + @"\(").Count;

    [Fact]
    public void A_milled_plate_is_one_solid_with_the_faces_of_the_drawing()
    {
        string step = Step(out var result, Plate);
        Assert.Equal((1, 0), (result.Bodies, result.Triangles));
        Assert.Empty(result.Notes);
        Assert.Equal(1, Count(step, "MANIFOLD_SOLID_BREP"));
        // Six of the block, the floor and four walls of the pocket; its four corners and the hole.
        Assert.Equal(11, Count(step, "PLANE"));
        Assert.Equal(Count(step, "ADVANCED_FACE"), result.Faces);
        var cylinders = Regex.Matches(step, @"CYLINDRICAL_SURFACE\('[^']*',#\d+,([\d.]+)\)").Select(m => double.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)).ToList();
        Assert.Equal(4, cylinders.Count(r => Math.Abs(r - 5) < 1e-6));
        Assert.Contains(cylinders, r => Math.Abs(r - 4) < 1e-6);
        Assert.All(cylinders, r => Assert.True(Math.Abs(r - 5) < 1e-6 || Math.Abs(r - 4) < 1e-6));
    }

    [Fact]
    public void Its_corners_are_exactly_where_the_drawing_has_them()
    {
        var path = Interpreter.Run(string.Join('\n', Plate));
        var stock = new StockFaces(StockProbe.ForAll(path, MaterialSimulation.RunAll(path, path.Settings!.Stock!, 300).Result));
        var shape = SolidBuilder.Build(new SolidFaces(stock, null, default), stock, default);
        Assert.True(SolidCheck.IsClosed(shape));
        Assert.True(SolidCheck.Worst(shape).Off < 1e-5);
        var corners = shape.Faces.SelectMany(f => f.Loops).SelectMany(l => l).SelectMany(e => new[] { e.Edge.A.At, e.Edge.B.At }).ToList();
        foreach (var meant in new Vec3[] { new(0, 0, 0), new(100, 60, -20), new(25, 20, -5), new(20, 25, 0), new(60, 35, -5), new(55, 40, 0) })
            Assert.Contains(corners, c => Vec3.Distance(c, meant) < 1e-5);
    }

    [Fact]
    public void Free_surfaces_become_flat_faces_and_that_is_told()
    {
        // A ball mill along a wave that rises and falls: neither plane nor cylinder.
        string[] wave = [.. Enumerable.Range(0, 21).Select(k => FormattableString.Invariant($"X{20 + 3 * k} Y{10 + 0.5 * k:0.0} Z{-2 - 1.5 * Math.Sin(k * 0.4):0.000}"))];
        Step(out var result, [.. Plate.Take(5), "T3 M6", "S1000 M3", "G0 X20 Y10 Z5", "G1 Z-2 F100", .. wave, "G0 Z5"]);
        Assert.Equal(1, result.Bodies);
        Assert.Contains(result.Notes, n => n.English.Contains("small flat faces"));
    }

    [Fact]
    public void A_part_cut_in_two_is_two_solids()
    {
        string step = Step(out var result, [.. Plate.Take(7), "G0 X50 Y-10 Z5", "G1 Z-21 F100", "Y70", "G0 Z5"]);
        Assert.Equal(2, result.Bodies);
        Assert.Equal(2, Count(step, "MANIFOLD_SOLID_BREP"));
        Assert.Equal(12, result.Faces);
    }

    [Fact]
    public void A_wire_part_has_its_walls_as_planes()
    {
        Written(StockFormat.Step, 800, out var result, "(CUTSIGHT WIRE D0.25)", "(CUTSIGHT STOCK X0 Y0 Z0 X40 Y30 Z10)", "G92 X-5 Y15", "G90 G17", "G1 X10 F3", "Y25", "X30", "Y5", "X10", "Y15", "X-5", "M30");
        Assert.True(result.Bodies >= 1 && result.Faces >= 6 * result.Bodies);
        Assert.Empty(result.Notes);
    }

    [Fact]
    public void Stl_has_the_volume_of_the_part()
    {
        byte[] file = Written(StockFormat.Stl, out var result, Plate);
        Assert.Equal(84 + 50 * result.Triangles, file.Length);
        Assert.Equal((uint)result.Triangles, BitConverter.ToUInt32(file, 80));
        Assert.False(Encoding.ASCII.GetString(file, 0, 5) == "solid");
        double volume = 0;
        for (int t = 0; t < result.Triangles; t++)
        {
            Vec3 At(int k) => new(BitConverter.ToSingle(file, 84 + 50 * t + 12 * k), BitConverter.ToSingle(file, 88 + 50 * t + 12 * k), BitConverter.ToSingle(file, 92 + 50 * t + 12 * k));
            volume += Vec3.Dot(At(1), Vec3.Cross(At(2), At(3))) / 6;
            Assert.True(Vec3.Dot(At(0), Vec3.Cross(At(2) - At(1), At(3) - At(1))) >= 0);
        }
        Assert.InRange(volume, PlateVolume - 5, PlateVolume + 5);
    }

    [Fact]
    public void ThreeMf_and_obj_hold_the_same_closed_surface()
    {
        using var zip = new ZipArchive(new MemoryStream(Written(StockFormat.ThreeMf, out var result, Plate)));
        Assert.Equal(["[Content_Types].xml", "_rels/.rels", "3D/3dmodel.model"], zip.Entries.Select(e => e.FullName));
        Assert.All(zip.Entries, e => XDocument.Load(e.Open()));
        var model = XDocument.Load(zip.GetEntry("3D/3dmodel.model")!.Open()).Root!;
        XNamespace core = model.Name.Namespace;
        Assert.Equal("millimeter", model.Attribute("unit")!.Value);
        double Number(XElement of, string name) => double.Parse(of.Attribute(name)!.Value, System.Globalization.CultureInfo.InvariantCulture);
        var mesh = new SolidTriangles([.. model.Descendants(core + "vertex").Select(v => new Vec3(Number(v, "x"), Number(v, "y"), Number(v, "z")))],
            [.. model.Descendants(core + "triangle").Select(t => ((int)Number(t, "v1"), (int)Number(t, "v2"), (int)Number(t, "v3")))]);
        Assert.Equal(result.Triangles, mesh.Triangles.Count);
        Assert.True(mesh.IsClosed);
        Assert.InRange(mesh.Volume, PlateVolume - 5, PlateVolume + 5);

        string[] obj = Encoding.UTF8.GetString(Written(StockFormat.Obj, out _, Plate)).Split('\n');
        Assert.Equal((mesh.Points.Count, mesh.Triangles.Count), (obj.Count(l => l.StartsWith("v ")), obj.Count(l => l.StartsWith("f "))));
    }

    // A shaft D50, 40 long; faced, turned to D40 up to a round of R5, with a chamfer of 2 at the front.
    private static readonly string[] Shaft =
    [
        "(CUTSIGHT LATHE)", "(CUTSIGHT STOCK D50 Z-40 Z0)", "(CUTSIGHT T1 TURN R0.4)", "G21 G18 G40 G99", "T0101", "G97 S1000 M3", "G0 X52 Z2",
        "G0 X48", "G1 Z-20 F0.2", "G0 X52 Z2", "G0 X40", "G1 Z-20", "G0 X52", "G0 Z2", "M30",
    ];

    [Theory]
    [InlineData(StockFormat.Step)]
    [InlineData(StockFormat.Stl)]
    public void A_turned_part_is_written_from_its_outline(StockFormat format)
    {
        var path = Interpreter.Run(string.Join('\n', Shaft));
        Assert.True(path.IsTurning);
        var bar = StockBox.Automatic(path)!;
        var outline = TurnedOutline.Of(path, bar, path.Moves.Count, 0, default);
        double grid = TurnedSimulation.Run(path, bar).Result.Volume;
        Assert.InRange(TurnedSolid.Volume(outline.Single()), grid * 0.999, grid * 1.001);
        Assert.InRange(TurnedSolid.Triangles(outline, 0.004).Volume, grid * 0.998, grid * 1.001);
        byte[] file = Written(format, out var result, Shaft);
        Assert.True(file.Length > 1000 && result.Notes.Count == 0);
        Assert.Equal(format == StockFormat.Step ? 1 : 0, result.Bodies);
    }

    [Fact]
    public void Turned_parts_at_random_are_closed_and_have_their_volume()
    {
        var random = new Random(11);
        for (int part = 0; part < 12; part++)
        {
            var lines = Shaft.Take(7).ToList();
            double radius = 24, z = 0;
            for (int cut = 0; cut < 6; cut++)
            {
                double depth = 0.5 + random.Next(1, 8) * 0.25;
                radius -= depth;
                double to = -30 + 3 * cut + random.Next(0, 5) * 0.5;
                lines.Add(FormattableString.Invariant($"G0 X{2 * radius:0.###} Z2"));
                lines.Add(FormattableString.Invariant($"G1 Z{to + 3:0.###} F0.2"));
                lines.Add(random.Next(3) switch
                {
                    0 => FormattableString.Invariant($"G2 X{2 * radius + 6:0.###} Z{to:0.###} R3"),
                    1 => FormattableString.Invariant($"G1 X{2 * radius + 4:0.###} Z{to:0.###}"),
                    _ => FormattableString.Invariant($"G1 X{2 * radius + 3:0.###}"),
                });
                lines.Add("G0 X52");
                z = to;
            }
            string program = string.Join('\n', [.. lines, "G0 Z5", "M30"]);
            var path = Interpreter.Run(program);
            var bar = StockBox.Automatic(path)!;
            // Also in the middle of a move.
            int move = part % 2 == 0 ? path.Moves.Count : path.Moves.Count / 2;
            var outline = TurnedOutline.Of(path, bar, move, part % 2 * 0.4, default);
            var shape = TurnedSolid.Of(outline);
            Assert.True(SolidCheck.IsClosed(shape), program);
            Assert.True(SolidCheck.Worst(shape).Off < 1e-3, program);
            var triangles = TurnedSolid.Triangles(outline, 0.004);
            Assert.True(triangles.IsClosed, program);
            var simulation = new TurnedSimulation(path, bar);
            simulation.AdvanceTo(move, part % 2 * 0.4);
            double grid = simulation.Current.Volume;
            Assert.True(Math.Abs(outline.Sum(TurnedSolid.Volume) / grid - 1) < 0.001, $"{outline.Sum(TurnedSolid.Volume)} and not {grid}\n{program}");
            Assert.True(Math.Abs(triangles.Volume / grid - 1) < 0.002, program);
        }
    }

    [Fact]
    public void The_stock_in_the_middle_of_the_program_can_be_written()
    {
        var path = Interpreter.Run(string.Join('\n', Plate));
        int drilling = path.Moves.Count - 3;
        var simulation = new MaterialSimulation(path, path.Settings!.Stock!, 300);
        simulation.AdvanceTo(drilling, 0);
        var file = new MemoryStream();
        var result = StockExport.Write(file, StockFormat.Step, new StockProbe(path, simulation.Current, drilling, 0, 1), "Part", null, default);
        Assert.Equal(15, result.Faces); // without the hole
    }

    [Fact]
    public void An_export_can_be_stopped()
    {
        var path = Interpreter.Run(string.Join('\n', Plate));
        var probe = StockProbe.ForAll(path, MaterialSimulation.RunAll(path, path.Settings!.Stock!, 300).Result);
        using var cancel = new CancellationTokenSource();
        Assert.ThrowsAny<OperationCanceledException>(() => StockExport.Write(new MemoryStream(), StockFormat.Step, probe, "Part", _ => cancel.Cancel(), cancel.Token));
    }

    [Theory]
    [InlineData("a.STP", StockFormat.Step)]
    [InlineData("a.b.iges", StockFormat.Iges)]
    [InlineData("a.3mf", StockFormat.ThreeMf)]
    [InlineData("a.nc", null)]
    public void The_ending_says_the_format(string name, StockFormat? format) => Assert.Equal(format, StockExport.FormatOf(name));

    [Fact]
    public void What_driven_tools_cut_on_a_lathe_is_told_to_be_missing()
    {
        string samples = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "samples");
        var path = Interpreter.Run(File.ReadAllText(Path.Combine(samples, "turn-driven-tools-fanuc.nc")));
        var result = StockExport.Write(new MemoryStream(), StockFormat.Step, path, StockBox.Automatic(path)!, path.Moves.Count, 0, "Part", null, default);
        Assert.Contains(result.Notes, n => n.English.Contains("driven tools"));
    }
}
