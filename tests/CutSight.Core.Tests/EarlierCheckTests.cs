using CutSight.Core.Analysis;
using CutSight.Core.GCode;
using CutSight.Core.Geometry;
using CutSight.Core.Machining;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>A later clamping says when a program before it runs into something itself.</summary>
public sealed class EarlierCheckTests : IDisposable
{
    private const string Head = "O1\n(CUTSIGHT STOCK X0 Y0 Z-20 X60 Y40 Z0)\n(CUTSIGHT FIXTURE NONE)\n(CUTSIGHT T1 D10 FL25 SO40)\nG21 G90 G17\nT1 M6\nS3000 M3\nG43 H1 Z50\n";
    private const string Clean = Head + "G0 X-10 Y2\nZ5\nG1 Z-10 F500\nX70\nG0 Z50\nM30\n";

    /// <summary>Line 12 goes across the block at rapid, 4 mm deep.</summary>
    private const string Crash = Head + "G0 X-10 Y20\nZ5\nG1 Z-4 F500\nG0 X70\nG0 Z50\nM30\n";

    private readonly string _folder = Directory.CreateTempSubdirectory("cutsight-").FullName;
    private readonly EarlierPrograms _programs = new((_, _) => new(new InterpreterOptions(), ProgramReading.Own));

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private void Put(string name, string text)
    {
        string file = Path.Combine(_folder, name);
        var before = File.Exists(file) ? File.GetLastWriteTimeUtc(file) : default;
        File.WriteAllText(file, text);
        if (File.GetLastWriteTimeUtc(file) == before)
            File.SetLastWriteTimeUtc(file, before.AddSeconds(1));
    }

    private static string After(string from, string code = "G0 X30 Y20 Z5\nG1 Z-3 F200\nG0 Z50") =>
        $"O2\n(CUTSIGHT STOCK FROM {from} UP BOTTOM ZERO LEFT FRONT)\n(CUTSIGHT FIXTURE NONE)\n(CUTSIGHT T2 D6 FL25 SO40)\nG21 G90 G17\nT2 M6\nS4000 M3\nG43 H2 Z50\n{code}\nM30\n";

    private Toolpath Read(string name)
    {
        string file = Path.Combine(_folder, name);
        return Interpreter.Run(File.ReadAllText(file), new InterpreterOptions { PartSource = _programs.For(file, default) });
    }

    private (IReadOnlyList<Diagnostic> Messages, ProgramCheck Check) Check(string name)
    {
        var path = Read(name);
        var found = EarlierCheck.Run(path);
        return ([.. EarlierCheck.Tell(path, found)], ProgramChecks.Find(path, new CheckInput { Before = found }).Single(c => c.Name.ToString() == "Programs of the clampings before"));
    }

    [Fact]
    public void A_clean_program_before_says_nothing()
    {
        Put("OP1.nc", Clean);
        Put("OP2.nc", After("OP1"));
        var (messages, check) = Check("OP2.nc");
        Assert.Empty(messages);
        Assert.Equal(CheckState.InOrder, check.State);
    }

    [Fact]
    public void A_rapid_through_its_stock_is_told_on_the_line_that_names_it()
    {
        Put("OP1.nc", Crash);
        Put("OP2.nc", After("OP1"));
        var (messages, check) = Check("OP2.nc");
        var one = Assert.Single(messages);
        Assert.Equal((1, DiagnosticSeverity.Warning), (one.Line, one.Severity));
        Assert.Contains("OP1.nc has a collision of its own on 1 line, the first on line 12: T1 goes 4 mm deep into the stock at rapid", one.Message);
        Assert.Equal((CheckState.Warning, 1), (check.State, check.Line));
        Assert.Contains("OP1.nc", check.Note!.ToString());
    }

    /// <summary>It is not an error of the later program itself, which stays clean.</summary>
    [Fact]
    public void The_later_program_has_no_error_of_its_own()
    {
        Put("OP1.nc", Crash);
        Put("OP2.nc", After("OP1"));
        var path = Read("OP2.nc");
        Assert.DoesNotContain(path.Diagnostics, d => d.Severity != DiagnosticSeverity.Info);
        Assert.Empty(MaterialSimulation.Run(path, path.Settings!.Stock!, 400).Collisions);
    }

    [Fact]
    public void Each_clamping_of_a_chain_is_told_for_itself()
    {
        Put("OP1.nc", Crash);
        Put("OP2.nc", After("OP1", "G0 X30 Y20 Z5\nG0 Z-3\nG0 Z50"));
        Put("OP3.nc", After("OP2"));
        var (messages, _) = Check("OP3.nc");
        Assert.Equal(2, messages.Count);
        Assert.StartsWith("OP1.nc has", messages[0].Message);
        Assert.StartsWith("OP2.nc has", messages[1].Message);

        // Only the first one.
        Put("OP2.nc", After("OP1"));
        (messages, _) = Check("OP3.nc");
        Assert.StartsWith("OP1.nc has", Assert.Single(messages).Message);
    }

    /// <summary>Nothing of its part changes with the vise, but what it runs into does.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void A_fixture_that_is_hit_is_told_and_seen_when_it_changes(int clampingsAfter)
    {
        string last = $"OP{clampingsAfter + 1}.nc", clamp = Clean.Replace("FIXTURE NONE", "CLAMP X20 Y-5 Z-20 X30 Y5 Z3");
        Put("OP1.nc", Clean);
        Put("OP2.nc", After("OP1"));
        Put("OP3.nc", After("OP2"));
        Assert.Empty(Check(last).Messages);
        Put("OP1.nc", clamp);
        var one = Assert.Single(Check(last).Messages);
        Assert.Equal(DiagnosticSeverity.Warning, one.Severity);
        Assert.Contains("deep into the fixture", one.Message);
        Put("OP1.nc", Clean);
        Assert.Empty(Check(last).Messages);
    }

    [Fact]
    public void What_was_found_is_kept_while_the_program_stays_as_it_is()
    {
        Put("OP1.nc", Crash);
        Put("OP2.nc", After("OP1"));
        var first = EarlierCheck.Run(Read("OP2.nc"))[0];
        Put("OP2.nc", After("OP1", "G0 X20 Y20 Z5\nG1 Z-2 F200\nG0 Z50"));
        Assert.Same(first, EarlierCheck.Run(Read("OP2.nc"))[0]);
        Put("OP1.nc", Crash.Replace("M30", "M30 (end)"));
        Assert.Same(first, EarlierCheck.Run(Read("OP2.nc"))[0]);
        Put("OP1.nc", Crash.Replace("Z-4", "Z-3"));
        Assert.NotSame(first, EarlierCheck.Run(Read("OP2.nc"))[0]);
    }

    /// <summary>The program before has a warning for it: a corner of the block is only cut if X and Y rapid each at its own speed.</summary>
    [Fact]
    public void What_is_only_possible_is_a_note()
    {
        Put("OP1.nc", Head + "G0 X-30 Y-10\nZ-5\nX20 Y150\nG0 Z50\nM30\n");
        Put("OP2.nc", After("OP1"));
        var (messages, check) = Check("OP2.nc");
        var one = Assert.Single(messages);
        Assert.Equal(DiagnosticSeverity.Info, one.Severity);
        Assert.StartsWith("OP1.nc may have a collision of its own on 1 line, the first on line 11: T1 goes", one.Message);
        Assert.Equal(CheckState.Limited, check.State);
    }

    /// <summary>A vise that is set in the viewer and not in the program.</summary>
    [Fact]
    public void What_holds_it_can_come_from_outside_the_program()
    {
        var path = Interpreter.Run(Clean.Replace("(CUTSIGHT FIXTURE NONE)\n", ""), new InterpreterOptions());
        var clamps = new SimpleFixture(null, [new StockBox(new Vec3(20, -5, -20), new Vec3(30, 5, 3))]);
        EarlierContacts With(PartHold? held) => new EarlierProgram("OP1.nc", path, path.Settings!.Stock, false, held).Contacts(default);
        Assert.Null(With(null).First);
        Assert.False(With(null).IsWhole);
        Assert.NotNull(With(new PartHold(clamps)).First);
        Assert.NotNull(With(new PartHold(SimpleFixture.None, clamps.Mesh(null))).First);
        Assert.False(With(new PartHold(SimpleFixture.None, IsMissing: true)).IsWhole);
    }

    [Fact]
    public void It_can_be_stopped_and_asked_for_again()
    {
        Put("OP1.nc", Crash);
        Put("OP2.nc", After("OP1"));
        var path = Read("OP2.nc");
        Assert.ThrowsAny<OperationCanceledException>(() => EarlierCheck.Run(path, new CancellationToken(true)));
        Assert.True(EarlierCheck.Run(path)[0].IsCertain);
    }

    [Fact]
    public void Samples_of_three_clampings_are_clean()
    {
        string file = Path.Combine(AppContext.BaseDirectory, "samples", "three-clampings", "OP3.nc");
        var path = Interpreter.Run(File.ReadAllText(file), new InterpreterOptions { PartSource = _programs.For(file, default) });
        var found = EarlierCheck.Run(path);
        Assert.Equal(["OP1.nc", "OP2.nc"], found.Select(f => f.Name));
        Assert.All(found, f => Assert.Null(f.First));
    }
}
