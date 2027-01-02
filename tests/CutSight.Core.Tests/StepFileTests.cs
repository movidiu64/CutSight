using System.Text;
using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Languages;
using CutSight.Core.Machining;
using CutSight.Core.Parts;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>
/// Reading STEP files with the converter. Most tests have a script in its place, which gives the answer that the test wrote.
/// The last ones need the real one: CUTSIGHT_STEP is its path (set in CI; see src/CutSight.Step/README.md).
/// </summary>
public sealed class StepFileTests : IDisposable
{
    private static readonly string? Real = Environment.GetEnvironmentVariable("CUTSIGHT_STEP") is { Length: > 0 } path ? path : null;

    private readonly string _root = Directory.CreateTempSubdirectory("cutsight-step").FullName;
    private readonly (string Converter, string Folder) _before = (StepFile.Converter, StepFile.Folder);

    public StepFileTests() => StepFile.Folder = Path.Combine(_root, "kept");

    private string Part => Path.Combine(_root, "part.step");

    private int Runs => File.Exists(Path.Combine(_root, "runs.txt")) ? File.ReadAllLines(Path.Combine(_root, "runs.txt")).Length : 0;

    public void Dispose()
    {
        (StepFile.Converter, StepFile.Folder) = _before;
        Directory.Delete(_root, true);
    }

    [Fact]
    public void Each_body_is_a_piece_of_the_model()
    {
        Answer("""{"bodies":[{"name":"A","triangles":2,"closed":true,"missing":0},{"name":"B","triangles":1,"closed":true,"missing":0}],"problems":[]}""", 3);
        var step = StepFile.Load(Part);
        Assert.Equal((2, 3), (step.Bodies, step.Mesh.Triangles.Count));
        Assert.Empty(step.Problems);
        Assert.Equal(new Vec3(12, 5, 0), step.Mesh.Bounds.Max);
        Assert.Equal(3, ModelFile.Load(Part).Triangles.Count);
    }

    [Fact]
    public void A_file_is_converted_again_only_when_it_changed()
    {
        Answer("""{"bodies":[{"name":"A","triangles":1,"closed":true,"missing":0}],"problems":[]}""", 1);
        Assert.False(StepFile.IsKept(Part));
        Assert.Null(StepFile.Find(Part));
        StepFile.Load(Part);
        Assert.True(StepFile.IsKept(Part));
        StepFile.Load(Part);
        Assert.Equal(1, Runs);
        File.WriteAllText(Part, "another part");
        Assert.False(StepFile.IsKept(Part));
        StepFile.Load(Part);
        Assert.Equal(2, Runs);
        // What was kept is damaged: made again.
        foreach (string kept in Directory.GetFiles(StepFile.Folder, "*.json"))
            File.WriteAllText(kept, "{");
        StepFile.Load(Part);
        Assert.Equal(3, Runs);
        Assert.Equal(4, Directory.GetFiles(StepFile.Folder).Length); // both parts, with their triangles
    }

    [Fact]
    public void A_model_that_cannot_be_kept_now_is_shown_all_the_same()
    {
        Answer("""{"bodies":[{"name":"A","triangles":1,"closed":true,"missing":0}],"problems":[]}""", 1);
        StepFile.Load(Part);
        // In the place of a file that another CutSight holds: nothing can be written there.
        string kept = Assert.Single(Directory.GetFiles(StepFile.Folder, "*.json"));
        File.Delete(kept);
        Directory.CreateDirectory(Path.Combine(kept, "held"));
        Assert.Equal(1, StepFile.Load(Part).Bodies);
        Assert.Equal(2, Runs);
        Assert.Single(Directory.GetFiles(StepFile.Folder)); // nothing of its own stays behind
    }

    [Fact]
    public void What_is_missing_is_told()
    {
        Answer("""
            {"bodies":[{"name":"A","triangles":1,"closed":false,"missing":2}],
            "problems":[{"kind":"left_out","part":"B","faces":0,"detail":""},{"kind":"unit","part":"","faces":0,"detail":""},{"kind":"something new","part":"","faces":0,"detail":""}]}
            """, 1);
        Assert.Equal(["1 body of the STEP file could not be read and is missing.", "2 faces of the STEP file could not be read and are missing: there is a gap in the model.",
            "The STEP file does not say its unit clearly: its sizes were taken as millimetres."], StepFile.Load(Part).Problems.Select(p => p.English));
        Answer("""{"bodies":[{"name":"A","triangles":1,"closed":false,"missing":0}],"problems":[]}""", 1);
        Assert.Equal("1 body of the STEP file is not closed: surfaces, not a solid.", Assert.Single(StepFile.Load(Part).Problems).English);
    }

    [Fact]
    public void The_reason_of_the_converter_is_shown()
    {
        Answer("", 0, "This is not a STEP file.");
        Assert.Equal("This is not a STEP file.", Assert.Throws<StepException>(() => StepFile.Load(Part)).Message);
        Assert.False(StepFile.IsKept(Part));
        Answer("not an answer", 1);
        Assert.Throws<StepException>(() => StepFile.Load(Part));
        Answer("""{"bodies":[{"name":"A","triangles":5,"closed":true,"missing":0}],"problems":[]}""", 1); // not the triangles it says
        Assert.Throws<StepException>(() => StepFile.Load(Part));
        StepFile.Converter = Path.Combine(_root, "none.exe");
        Assert.Contains("none.exe is missing", Assert.Throws<StepException>(() => StepFile.Load(Part)).Message);
    }

    [Fact]
    public void Reading_can_be_stopped()
    {
        Answer("""{"bodies":[],"problems":[]}""", 0);
        using var stopped = new CancellationTokenSource();
        stopped.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => StepFile.Load(Part, stopped.Token));
        Assert.False(StepFile.IsKept(Part));
    }

    [Theory]
    [InlineData("a.step", true, true)]
    [InlineData(@"C:\parts\a.STP", true, true)]
    [InlineData("a.stl", false, true)]
    [InlineData("a.nc", false, false)]
    [InlineData(null, false, false)]
    public void A_model_is_known_by_its_name(string? path, bool step, bool model) => Assert.Equal((step, model), (StepFile.IsStep(path), ModelFile.IsModel(path)));

    [Fact]
    public void The_sample_program_makes_the_sample_part()
    {
        if (Real is null)
            return;
        StepFile.Converter = Real;
        string samples = Path.Combine(ExpectedMovesTests.Root, "samples");
        var step = StepFile.Load(Path.Combine(samples, "guide-plate.step"));
        Assert.Empty(step.Problems);
        Assert.Equal(1, step.Bodies);
        Assert.Equal(new Vec3(-60, -40, -20), step.Mesh.Bounds.Min);
        Assert.Equal(new Vec3(60, 40, 0), step.Mesh.Bounds.Max);

        var run = MaterialSimulation.Run(Interpreter.Run(File.ReadAllText(Path.Combine(samples, "guide-plate.nc"))), new StockBox(step.Mesh.Bounds.Min, step.Mesh.Bounds.Max), 1200);
        var compared = PartTop.Build(step.Mesh, run.Result).Compare(run.Result, 0.05);
        Assert.Equal((0, 0), (compared.Gouged, compared.Left));
    }

    [Fact]
    public void A_file_that_is_no_step_file_is_refused_with_a_reason()
    {
        if (Real is null)
            return;
        StepFile.Converter = Real;
        File.WriteAllText(Part, "solid plate");
        Assert.NotEmpty(Assert.Throws<StepException>(() => StepFile.Load(Part)).Message);
    }

    /// <summary>A converter that gives this report and so many triangles, or fails with the reason. The part file is written anew.</summary>
    private void Answer(string report, int triangles, string? fails = null)
    {
        File.WriteAllText(Part, $"part {Guid.NewGuid()}");
        File.WriteAllText(Path.Combine(_root, "report.json"), report);
        var stl = new MemoryStream();
        using (var writer = new BinaryWriter(stl, Encoding.ASCII, leaveOpen: true))
        {
            writer.Write(new byte[80]);
            writer.Write(triangles);
            for (int i = 0; i < triangles; i++)
            {
                foreach (float value in new float[] { 0, 0, 1, 5 * i, 0, 0, (5 * i) + 2, 0, 0, 5 * i, 5, 0 })
                    writer.Write(value);
                writer.Write((ushort)0);
            }
        }
        File.WriteAllBytes(Path.Combine(_root, "answer.stl"), stl.ToArray());
        bool windows = OperatingSystem.IsWindows();
        StepFile.Converter = Path.Combine(_root, windows ? "converter.cmd" : "converter.sh");
        string[] lines = windows
            ? ["@echo off", "cd /d \"%~dp0\"", "echo run>>runs.txt", fails is null ? "copy /y answer.stl \"%~2\" >nul" : $"echo {fails}>&2", fails is null ? "type report.json" : "exit 1"]
            : ["#!/bin/sh", "cd \"$(dirname \"$0\")\"", "echo run >>runs.txt", fails is null ? "cp answer.stl \"$2\"" : $"echo '{fails}' >&2", fails is null ? "cat report.json" : "exit 1"];
        File.WriteAllText(StepFile.Converter, string.Join(windows ? "\r\n" : "\n", lines) + (windows ? "\r\n" : "\n"));
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(StepFile.Converter, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    [Fact]
    public void The_real_converter_writes_the_cut_stock_as_iges()
    {
        if (Real is null)
            return;
        StepFile.Converter = Real;
        var path = Interpreter.Run("(CUTSIGHT STOCK X0 Y0 Z-20 X100 Y60 Z0)\n(CUTSIGHT T1 D10 FL30)\nG90 G17\nT1 M6\nS1000 M3\nG0 X30 Y30 Z5\nG1 Z-5 F100\nX60\nG0 Z5\nM30");
        var probe = StockProbe.ForAll(path, MaterialSimulation.RunAll(path, path.Settings!.Stock!, 300).Result);
        var file = new MemoryStream();
        var result = Core.Export.StockExport.Write(file, Core.Export.StockFormat.Iges, probe, "Part", null, default);
        Assert.Equal((1, 11), (result.Bodies, result.Faces)); // the block, and a slot: its floor, two walls and two round ends
        Assert.Contains("S      1", Encoding.ASCII.GetString(file.ToArray()));
    }

    [Fact]
    public void The_real_converter_takes_a_round_that_comes_to_a_point()
    {
        if (Real is null)
            return;
        StepFile.Converter = Real;
        var path = Interpreter.Run("(CUTSIGHT STOCK X0 Y0 Z-15 X80 Y40 Z0)\n(CUTSIGHT T1 D8 BALL FL60)\nG21 G90 G17\nT1 M6\nS3000 M3\nG0 X43 Y20 Z5\nG1 Z-8 F400\nG3 X43 Y20 I-3 J0\nG0 Z50\nM30");
        var probe = StockProbe.ForAll(path, MaterialSimulation.RunAll(path, path.Settings!.Stock!, 800).Result);
        var file = new MemoryStream();
        var result = Core.Export.StockExport.Write(file, Core.Export.StockFormat.Iges, probe, "Part", null, default);
        Assert.Equal((1, 8), (result.Bodies, result.Faces)); // the block, the wall and the round at its foot
    }
}
