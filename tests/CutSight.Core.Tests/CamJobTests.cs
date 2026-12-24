using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Parts;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>The folder that a CAM program writes beside an NC program: part, stock, fixtures, tools and zero.</summary>
public sealed class CamJobTests : IDisposable
{
    /// <summary>A plate 80 × 50 × 15 around the middle of the model, standing on Z0, with a slot 8 wide and 5 deep; zero at a top corner.</summary>
    private static readonly Vec3 Origin = new(-40, -25, 15);

    private const string Program = """
        G21
        G90 G17 G54
        (T3 D8 FLAT END MILL)
        T3 M6
        S4000 M3
        G43 H3 G0 X20 Y25 Z10
        G1 Z-5 F200
        G1 X60 F600
        G0 Z10
        M30
        """;

    private readonly string _root = Directory.CreateTempSubdirectory("cutsight-cam").FullName;

    private string Folder => Path.Combine(_root, "plate.sim");

    private string Nc => Path.Combine(_root, "plate.nc");

    public void Dispose() => Directory.Delete(_root, true);

    [Fact]
    public void The_slot_of_the_program_is_the_slot_of_the_part()
    {
        Write();
        var job = CamJob.Load(Folder);
        Assert.Empty(job.Problems);
        Assert.Equal(new StockBox(new Vec3(0, 0, -15), new Vec3(80, 50, 0)), job.Stock);
        Assert.Equal(new Vec3(0, 0, -15), job.Part!.Bounds.Min);
        Assert.Equal(new Vec3(80, 50, 0), job.Part.Bounds.Max);

        var path = Run(Program, job);
        var stock = MaterialSimulation.Run(path, job.Stock!, 800).Result;
        var compared = PartTop.Build(job.Part, stock).Compare(stock, 0.02);
        Assert.Equal(0, compared.Gouged);
        // The ends of the slot are round where the part has corners.
        Assert.InRange((double)compared.InTolerance / compared.Cells, 0.99, 1);
        var message = Assert.Single(job.Check(path));
        Assert.Equal(DiagnosticSeverity.Info, message.Severity);
        Assert.Equal("From plate.sim: the part, the stock, T3. The zero of G54 is at X-40 Y-25 Z15 mm of the model.", message.Message);
    }

    [Fact]
    public void The_sample_belongs_to_its_folder()
    {
        string program = Path.Combine(ExpectedMovesTests.Root, "samples", "mill-cam-folder.nc");
        var job = CamJob.Load(CamJob.Beside(program)!);
        var path = Run(File.ReadAllText(program), job);
        Assert.Single(job.Check(path));
        var run = MaterialSimulation.Run(path, job.Stock!, 400);
        Assert.Empty(run.Collisions);
        Assert.Empty(FixtureCheck.Run(path, job.Fixture!).Hits);
        var compared = PartTop.Build(job.Part!, run.Result).Compare(run.Result, 0.02);
        Assert.InRange((double)compared.InTolerance / compared.Cells, 0.999, 1);
    }

    [Theory] // A round corner is short lines in the model: whichever cells fall between them and the arc, the wall is not cut into.
    [InlineData(300)]
    [InlineData(800)]
    [InlineData(1111)]
    [InlineData(2000)]
    [InlineData(3200)]
    public void The_corners_of_the_sample_are_in_tolerance_at_every_quality(int cells)
    {
        string program = Path.Combine(ExpectedMovesTests.Root, "samples", "mill-cam-folder.nc");
        var job = CamJob.Load(CamJob.Beside(program)!);
        var run = MaterialSimulation.Run(Run(File.ReadAllText(program), job), job.Stock!, cells);
        var compared = PartTop.Build(job.Part!, run.Result).Compare(run.Result, 0.05);
        Assert.Equal((0, 0), (compared.Gouged, compared.Left));
    }

    [Theory]
    [InlineData("plate.nc", "plate.sim", true)]
    [InlineData("plate", "plate.sim", true)]
    [InlineData("plate.v2.nc", "plate.v2.sim", true)]
    [InlineData("plate.nc", "plate.nc.sim", true)]
    [InlineData("plate.nc", "other.sim", false)]
    public void The_folder_has_the_name_of_the_program(string program, string folder, bool found)
    {
        Write(folder: folder);
        Assert.Equal(found ? Path.Combine(_root, folder) : null, CamJob.Beside(Path.Combine(_root, program)));
    }

    [Fact]
    public void Without_a_folder_or_a_place_there_is_nothing()
    {
        Assert.Null(CamJob.Beside(Nc));
        Directory.CreateDirectory(Folder); // of something else
        Assert.Null(CamJob.Beside(Nc));
        Assert.Null(CamJob.Beside(null));
        Assert.Null(CamJob.Beside("new 1"));
    }

    [Fact]
    public void A_lathe_does_not_get_its_tools()
    {
        Write(tools: """{"number":1,"dia_mm":8,"corner_radius_mm":0}""");
        var lathe = new InterpreterOptions { Dialect = ControlCatalog.All["fanuc-lathe"].Dialect };
        const string program = "T0101\nG96 S150 M3\nG0 X50 Z2\nG1 Z-20 F0.2\nM30";
        Assert.Equal(Interpreter.Run(program, lathe).Tools[1], Interpreter.Run(program, CamJob.Load(Folder).Apply(lathe)).Tools[1]);
    }

    [Fact]
    public void Tools_come_with_their_shank_and_holder()
    {
        Write(tools: """
            {"number":3,"name":"EM8","dia_mm":8,"corner_radius_mm":0,"flute_length_mm":20,"stickout_mm":45,"shank_dia_mm":10,
             "holder":{"name":null,"segments":[{"height_mm":30,"dia_lower_mm":28,"dia_upper_mm":40},{"height_mm":25,"dia_lower_mm":50,"dia_upper_mm":50}]}},
            {"number":4,"dia_mm":6,"corner_radius_mm":3,"flute_length_mm":12,"stickout_mm":30,"holder":{"name":"assumed (machine default)","segments":[{"height_mm":35,"dia_lower_mm":44,"dia_upper_mm":44}]}},
            {"number":5,"dia_mm":12,"corner_radius_mm":1.5},
            {"number":6,"corner_radius_mm":1}
            """);
        var job = CamJob.Load(Folder);
        var mill = job.Tools[3];
        Assert.Equal((ToolShape.Flat, 8, 20, 45, 10), (mill.Shape, mill.Diameter, mill.FluteLength, mill.StickOut, mill.ShankDiameter));
        Assert.Equal([new HolderStep(28, 30, 40), new HolderStep(50, 25)], mill.Holder!.Steps);
        Assert.Equal(ToolShape.Ball, job.Tools[4].Shape);
        Assert.Null(job.Tools[4].Holder); // assumed there too
        Assert.Equal((ToolShape.Bull, 1.5), (job.Tools[5].Shape, job.Tools[5].CornerRadius));
        Assert.False(job.Tools.ContainsKey(6));
        Assert.Contains(job.Problems, p => p.Message.Contains("T6 is left out"));
    }

    [Fact]
    public void A_comment_of_the_program_wins_and_the_tool_table_loses()
    {
        Write();
        var job = CamJob.Load(Folder);
        var table = new InterpreterOptions { Tools = new Dictionary<int, ToolDefinition> { [3] = new(3, ToolShape.Flat, 8, FluteLength: 99), [7] = new(7, ToolShape.Ball, 4) } };
        var path = Interpreter.Run(Program, job.Apply(table));
        Assert.Equal(20, path.Tools[3].FluteLength);
        Assert.Equal(4, path.Tools[7].Diameter);
        path = Interpreter.Run("(CUTSIGHT T3 D8 FL11)\n" + Program, job.Apply(table));
        Assert.Equal(11, path.Tools[3].FluteLength);
    }

    [Fact]
    public void A_tool_of_another_size_in_the_program_is_told_and_a_drill_stays_a_drill()
    {
        Write();
        var job = CamJob.Load(Folder);
        var path = Run(Program.Replace("D8 FLAT END MILL", "D10 FLAT END MILL"), job);
        Assert.Contains(path.Diagnostics, d => d.Severity == DiagnosticSeverity.Warning && d.Message.Contains("T3 is Ø10 mm in the program and Ø8 mm in the folder"));
        path = Run(Program.Replace("D8 FLAT END MILL", "D8 DRILL 140 DEG"), job);
        Assert.Equal((ToolShape.Drill, 140, 20), (path.Tools[3].Shape, path.Tools[3].PointAngle, path.Tools[3].FluteLength));
        Assert.DoesNotContain(path.Diagnostics, d => d.Severity == DiagnosticSeverity.Warning);
    }

    [Fact]
    public void The_message_about_the_radius_names_the_folder()
    {
        Write();
        var path = Run(Program.Replace("G1 X60 F600", "G41 D3 G1 X30 Y29 F600\nG1 X60\nG40 G1 Y25"), CamJob.Load(Folder));
        Assert.Contains(path.Diagnostics, d => d.Message.StartsWith("Cutter radius 4 for T3 taken from the folder of the CAM program"));
    }

    [Theory]
    [InlineData("G1 Z-5 F200", "G1 Z-6.5 F200", "cuts to Z-6.5 here and to Z-5 in the folder")]
    [InlineData("G1 X60 F600", "G1 X50 F600", "cuts to X50 here and to X60 in the folder")]
    [InlineData("G1 X60 F600", "G1 X60 Y27 F600", "cuts to Y27 here and to Y25 in the folder")]
    public void A_program_that_was_changed_is_told(string from, string to, string says)
    {
        Write();
        var job = CamJob.Load(Folder);
        var warning = Assert.Single(job.Check(Run(Program.Replace(from, to), job)), m => m.Severity == DiagnosticSeverity.Warning);
        Assert.Contains(says, warning.Message);
    }

    [Fact]
    public void Arcs_cut_up_in_other_places_are_the_same_path()
    {
        // The plan has a circle in two halves, the program in quarters.
        Write(plan: "Rapid -10000 0 25000\nPlunge -10000 0 10000 F1\nArc 10000 0 10000 F1 I0 J0 S1\nArc -10000 0 10000 F1 I0 J0 S1");
        var job = CamJob.Load(Folder);
        var path = Run(Program.Replace("X20 Y25", "X30 Y25").Replace("G1 X60 F600", "G3 X40 Y15 I10 F600\nG3 X50 Y25 J10\nG3 X40 Y35 I-10\nG3 X30 Y25 J-10"), job);
        Assert.Single(job.Check(path));
    }

    [Fact]
    public void Another_work_offset_moves_everything_with_it()
    {
        Write(offset: "G55");
        var job = CamJob.Load(Folder);
        Assert.Equal(55, job.WorkCode);
        var path = Run("(CUTSIGHT G54 X10 Y0 Z0)\n(CUTSIGHT G55 X110 Y5 Z-2)\n" + Program.Replace("G54", "G55"), job);
        var placed = job.At(path.WorkPlaces[55]);
        Assert.Equal(new Vec3(100, 5, -17), placed.Stock!.Min);
        Assert.Equal(new Vec3(180, 55, -2), placed.Part!.Bounds.Max);
        Assert.Single(placed.Check(path));

        // In G54 it cuts elsewhere than the folder says.
        path = Run(Program, job);
        Assert.Contains(job.Check(path), m => m.Severity == DiagnosticSeverity.Warning && m.Message.Contains("is for G55"));
    }

    [Fact]
    public void Fixtures_are_kept_apart_and_the_table_is_left_out()
    {
        Write(fixtures: true);
        var job = CamJob.Load(Folder);
        Assert.Equal(2, job.Fixtures);
        Assert.Equal(2, job.Fixture!.Pieces.Distinct().Count());
        Assert.Equal(new Vec3(-10, 10, -15), job.Fixture.Bounds.Min);
        Assert.Equal(new Vec3(90, 40, 5), job.Fixture.Bounds.Max);
        var messages = job.Check(Run(Program, job));
        Assert.Contains(messages, m => m.Message.Contains("2 fixtures"));
        Assert.Contains(messages, m => m.Message.Contains("the table of the machine is left out"));
    }

    [Fact]
    public void A_round_stock_and_one_from_a_mesh()
    {
        Write(stock: """ "analytic_stock":{"shape":"cylindrical","extents_mm":{"min":[-45,-45,0],"max":[45,45,16]}} """);
        Assert.Equal(StockBox.Cylinder(40, 25, 90, -15, 1), CamJob.Load(Folder).Stock);
        Write(stock: """ "stock":{"file":"part.stl"} """);
        var stock = CamJob.Load(Folder).Stock!;
        Assert.Equal((StockShape.Mesh, new Vec3(0, 0, -15)), (stock.Shape, stock.Min));
    }

    [Theory]
    [InlineData("camcraft.sim-bundle.v1", "something.v9", "CutSight knows camcraft.sim-bundle.v1")]
    [InlineData("\"units\":\"mm\",\"frame\"", "\"units\":\"inch\",\"frame\"", "not in mm")]
    [InlineData("\"x_axis\":[1,0,0]", "\"x_axis\":[0,1,0]", "turned")]
    [InlineData("\"G54\"", "\"G59.1\"", "not one of G54 to G59")]
    [InlineData("\"origin\"", "\"elsewhere\"", "no origin")]
    [InlineData("{", "", "nothing is taken over")]
    public void Without_a_sure_place_nothing_is_taken(string from, string to, string why)
    {
        Write();
        string file = Path.Combine(Folder, "setup.json"), text = File.ReadAllText(file);
        Assert.Contains(from, text);
        File.WriteAllText(file, text.Replace(from, to));
        var job = CamJob.Load(Folder);
        Assert.Contains(why, Assert.Single(job.Problems).Message);
        Assert.True(job.Part is null && job.Stock is null && job.Fixture is null && job.Tools.Count == 0);
        Assert.Equal(DiagnosticSeverity.Warning, Assert.Single(job.Check(Run(Program, job))).Severity);
    }

    [Fact]
    public void A_file_that_cannot_be_read_does_not_take_the_others_along()
    {
        Write();
        File.WriteAllText(Path.Combine(Folder, "part.stl"), "not a part");
        File.WriteAllText(Path.Combine(Folder, "tools.json"), "[");
        var job = CamJob.Load(Folder);
        Assert.Null(job.Part);
        Assert.NotNull(job.Stock);
        Assert.Equal(2, job.Problems.Count);
    }

    [Fact]
    public void No_file_outside_the_folder_is_read()
    {
        Write();
        File.Copy(Path.Combine(Folder, "part.stl"), Path.Combine(_root, "part.stl"));
        string file = Path.Combine(Folder, "setup.json");
        File.WriteAllText(file, File.ReadAllText(file).Replace("\"part.stl\"", "\"../part.stl\""));
        var job = CamJob.Load(Folder);
        Assert.Null(job.Part);
        Assert.Contains("is not in the folder", Assert.Single(job.Problems).Message);
    }

    [Fact]
    public void It_is_for_mills_only()
    {
        Write();
        var job = CamJob.Load(Folder);
        var lathe = Interpreter.Run("G50 S2000\nT0101\nG96 S150 M3\nG0 X50 Z2\nG1 Z-20 F0.2\nM30", new InterpreterOptions { Dialect = ControlCatalog.All["fanuc-lathe"].Dialect });
        Assert.True(lathe.IsTurning);
        Assert.Contains("left out", Assert.Single(job.Check(lathe)).Message);
    }

    [Fact]
    public void The_stamp_changes_with_the_files()
    {
        Write();
        string before = CamJob.Stamp(Folder);
        Assert.Equal(before, CamJob.Stamp(Folder));
        File.AppendAllText(Path.Combine(Folder, "tools.json"), " ");
        Assert.NotEqual(before, CamJob.Stamp(Folder));
        Assert.Equal("", CamJob.Stamp(Path.Combine(_root, "none.sim")));
    }

    private static Toolpath Run(string program, CamJob job) => Interpreter.Run(program, job.Apply(new InterpreterOptions()));

    // ---------------------------------------------------------------- the folder, in the frame of the setup

    private void Write(string folder = "plate.sim", string offset = "G54", string? tools = null, string? plan = null, string? stock = null, bool fixtures = false)
    {
        string dir = Directory.CreateDirectory(Path.Combine(_root, folder)).FullName;
        Directory.CreateDirectory(Path.Combine(dir, "plan"));
        // The slot from X-24 to X24 at Y0 (the cutter from X-20 to X20), its floor at Z10.
        var (a, b) = (Origin, new Vec3(40, 25, 15));
        File.WriteAllBytes(Path.Combine(dir, "part.stl"), Stl(
        [
            .. Box(new(a.X, a.Y, 0), new(b.X, b.Y, 10)), .. Box(new(a.X, a.Y, 10), new(b.X, -4, 15)), .. Box(new(a.X, 4, 10), new(b.X, b.Y, 15)),
            .. Box(new(a.X, -4, 10), new(-24, 4, 15)), .. Box(new(24, -4, 10), new(b.X, 4, 15)),
        ]));
        File.WriteAllText(Path.Combine(dir, "plan", "01.cl"), "; HSMW-CL v2 scale=0.001mm moves=4\nSTART -20000 0 25000\n"
            + (plan ?? "Rapid -20000 0 25000\nPlunge -20000 0 10000 F200000\nFeed 20000 0 10000 F600000\nRapid 20000 0 25000") + "\n");
        tools ??= """{"number":3,"name":"EM8","dia_mm":8,"corner_radius_mm":0,"flute_length_mm":20,"stickout_mm":45,"shank_dia_mm":8}""";
        File.WriteAllText(Path.Combine(dir, "tools.json"), """{"units":"mm","tools":[""" + tools + "]}");
        string holding = "";
        if (fixtures)
        {
            Directory.CreateDirectory(Path.Combine(dir, "workholding"));
            File.WriteAllBytes(Path.Combine(dir, "workholding", "01.stl"), Stl(Box(new(-50, -15, 0), new(-40, 15, 20))));
            File.WriteAllBytes(Path.Combine(dir, "workholding", "02.stl"), Stl(Box(new(40, -15, 0), new(50, 15, 20))));
            File.WriteAllBytes(Path.Combine(dir, "workholding", "03.stl"), Stl(Box(new(-300, -200, -50), new(300, 200, 0))));
            holding = """{"file":"workholding/01.stl","provenance":"job_setup_fixture"},{"file":"workholding/02.stl","provenance":"job_setup_fixture"},{"file":"workholding/03.stl","provenance":"machine_table"}""";
        }
        stock ??= """ "analytic_stock":{"shape":"rectangular","extents_mm":{"min":[-40,-25,0],"max":[40,25,15]}} """;
        File.WriteAllText(Path.Combine(dir, "setup.json"), """
            {"units":"mm","wcs_frames":{"G54":{"origin":[-40,-25,15],"x_axis":[1,0,0],"y_axis":[0,1,0],"z_axis":[0,0,1],"units":"mm"}},
             "sim_bundle":{"schema":"camcraft.sim-bundle.v1","units":"mm","frame":"setup","part":{"file":"part.stl"}, STOCK ,
              "plan":{"operations":[{"name":"Slot","tool_number":3,"file":"plan/01.cl"}]},"workholding":[HOLDING]}}
            """.Replace("STOCK", stock).Replace("HOLDING", holding).Replace("G54", offset));
    }

    private static List<(Vec3, Vec3, Vec3)> Box(Vec3 min, Vec3 max)
    {
        Vec3 P(int i) => new((i & 1) == 0 ? min.X : max.X, (i & 2) == 0 ? min.Y : max.Y, (i & 4) == 0 ? min.Z : max.Z);
        int[] corners = [0, 2, 1, 1, 2, 3, 4, 5, 6, 5, 7, 6, 0, 1, 4, 1, 5, 4, 2, 6, 3, 3, 6, 7, 0, 4, 2, 2, 4, 6, 1, 3, 5, 3, 7, 5];
        return [.. corners.Chunk(3).Select(t => (P(t[0]), P(t[1]), P(t[2])))];
    }

    private static byte[] Stl(List<(Vec3 A, Vec3 B, Vec3 C)> triangles)
    {
        using var stream = new MemoryStream();
        using var w = new BinaryWriter(stream);
        w.Write(new byte[80]);
        w.Write(triangles.Count);
        foreach (var (a, b, c) in triangles)
        {
            foreach (var v in new[] { Vec3.Zero, a, b, c })
            {
                w.Write((float)v.X);
                w.Write((float)v.Y);
                w.Write((float)v.Z);
            }
            w.Write((short)0);
        }
        return stream.ToArray();
    }
}
