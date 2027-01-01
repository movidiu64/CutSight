using CutSight.Core.GCode;
using CutSight.Core.Machining;
using CutSight.Core.Toolpaths;

namespace CutSight.Core.Tests;

/// <summary>The programs of a part in a folder: which come before and after, and how the ones before are read and kept.</summary>
public sealed class PartProgramsTests : IDisposable
{
    private const string First = "O1\n(CUTSIGHT STOCK X0 Y0 Z-20 X60 Y40 Z0)\n(CUTSIGHT T1 D10)\nG21 G90 G17\nT1 M6\nS3000 M3\nG0 X-10 Y2\nZ5\nG1 Z-10 F500\nX70\nG0 Z50\nM30\n";

    private readonly string _folder = Directory.CreateTempSubdirectory("cutsight-").FullName;
    private int _read;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string Put(string name, string text)
    {
        string file = Path.Combine(_folder, name);
        var before = File.Exists(file) ? File.GetLastWriteTimeUtc(file) : default;
        File.WriteAllText(file, text);
        if (File.GetLastWriteTimeUtc(file) == before)
            File.SetLastWriteTimeUtc(file, before.AddSeconds(1));
        return file;
    }

    private static string After(string from, string code = "G0 X30 Y20 Z5\nG1 Z-3 F200\nG0 Z50") => $"O2\n(CUTSIGHT STOCK FROM {from})\n(CUTSIGHT T2 D6)\nG21 G90 G17\nT2 M6\nS4000 M3\n{code}\nM30\n";

    private EarlierPrograms Programs(Func<string, string>? stamp = null) => new((_, _) =>
    {
        _read++;
        return new(new InterpreterOptions(), ProgramReading.Own);
    }, stamp);

    private Toolpath Run(EarlierPrograms programs, string file) => Interpreter.Run(File.ReadAllText(file), new InterpreterOptions { PartSource = programs.For(file, default) });

    [Fact]
    public void Each_program_starts_from_the_one_before()
    {
        Put("OP1.nc", First);
        Put("OP2.nc", After("OP1 UP BACK ZERO LEFT FRONT"));
        string third = Put("OP3.nc", After("OP2.nc UP BOTTOM ZERO LEFT FRONT"));
        var path = Run(Programs(), third);
        Assert.DoesNotContain(path.Diagnostics, d => d.Severity != DiagnosticSeverity.Info);
        Assert.Equal(2, _read);
        Assert.Equal((60, 20, 40), (path.Settings!.Stock!.Size.X, path.Settings.Stock.Size.Y, path.Settings.Stock.Size.Z));
        Assert.Equal("OP2.nc", path.Settings.Before!.Name);
        Assert.Equal("OP1.nc", path.Settings.Before.Path.Settings!.Before!.Name);
    }

    /// <summary>The programs that people try first: a plate of 80 × 60 × 30, faced to 29, then drilled from two sides.</summary>
    [Fact]
    public void Samples_of_three_clampings_follow_each_other()
    {
        string folder = Path.Combine(AppContext.BaseDirectory, "samples", "three-clampings");
        foreach (string name in new[] { "OP1.nc", "OP2.nc", "OP3.nc" })
        {
            var path = Run(Programs(), Path.Combine(folder, name));
            Assert.DoesNotContain(path.Diagnostics, d => d.Severity != DiagnosticSeverity.Info);
            if (name == "OP1.nc")
                continue;
            var stock = path.Settings!.Stock!;
            Assert.Equal((80, 29, 60), (Math.Round(stock.Size.X, 2), Math.Round(stock.Size.Y, 2), Math.Round(stock.Size.Z, 2)));
            Assert.Empty(MaterialSimulation.RunAll(path, stock).Collisions);
        }
        Assert.Equal(3, new PartPrograms().Of(Path.Combine(folder, "OP1.nc"), File.ReadAllText(Path.Combine(folder, "OP1.nc"))).Count);
    }

    [Fact]
    public void One_that_has_not_changed_is_not_read_again()
    {
        Put("OP1.nc", First);
        string second = Put("OP2.nc", After("OP1 UP BACK ZERO LEFT FRONT"));
        string third = Put("OP3.nc", After("OP2 ZERO LEFT FRONT"));
        var programs = Programs();
        var stock = Run(programs, third).Settings!.Stock;
        Assert.Same(stock, Run(programs, third).Settings!.Stock);
        Assert.Equal(2, _read);

        // A change of the first one goes through the second.
        Put("OP1.nc", First.Replace("Z-10", "Z-12"));
        Assert.NotEqual(stock, Run(programs, third).Settings!.Stock);
        Assert.Equal(4, _read);
        Assert.NotNull(Run(programs, second).Settings!.Stock);
        Assert.Equal(4, _read);
    }

    [Fact]
    public void What_was_cut_stays_when_a_change_does_not_count()
    {
        Put("OP1.nc", First);
        string second = Put("OP2.nc", After("OP1 UP BACK ZERO LEFT FRONT"));
        string settings = "one";
        var programs = Programs(_ => settings);
        var stock = Run(programs, second).Settings!.Stock;
        settings = "two";
        Assert.Same(stock, Run(programs, second).Settings!.Stock);
        Put("OP1.nc", First.Replace("M30", "M30 (end)"));
        Assert.Same(stock, Run(programs, second).Settings!.Stock);
        Assert.Equal(3, _read);
    }

    /// <summary>Every key that is pressed cancels the reading before it. What that one kept is good for the next all the same.</summary>
    [Fact]
    public void A_reading_that_was_cancelled_does_not_stop_the_next()
    {
        Put("OP1.nc", First);
        Put("OP2.nc", After("OP1 UP BACK ZERO LEFT FRONT"));
        Put("OP3.nc", After("OP2 ZERO LEFT FRONT"));
        string fourth = Put("OP4.nc", After("OP3 ZERO LEFT FRONT"));
        var programs = Programs();
        using (var cancel = new CancellationTokenSource())
        {
            Assert.NotNull(programs.For(fourth, cancel.Token)!("OP3"));
            cancel.Cancel();
            Assert.Throws<OperationCanceledException>(() => programs.For(fourth, cancel.Token)!("OP3"));
        }
        Assert.DoesNotContain(Run(programs, fourth).Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(3, _read);
    }

    /// <summary>Copied over the old one by a program that keeps the date, and by chance as long.</summary>
    [Fact]
    public void Another_file_with_the_same_date_and_length_is_seen()
    {
        string first = Put("OP1.nc", First);
        Put("OP2.nc", After("OP1 UP BACK ZERO LEFT FRONT"));
        string third = Put("OP3.nc", After("OP2 ZERO LEFT FRONT"));
        var programs = Programs();
        var stock = Run(programs, third).Settings!.Stock;
        var date = File.GetLastWriteTimeUtc(first);
        File.WriteAllText(first, First.Replace("Z-10", "Z-12"));
        File.SetLastWriteTimeUtc(first, date);
        // Looked at in passing it is still the same.
        Assert.Equal(stock, Interpreter.Run(File.ReadAllText(third), new InterpreterOptions { PartSource = programs.For(third, default, glance: true) }).Settings!.Stock);
        var now = Run(programs, third).Settings!.Stock;
        Assert.NotEqual(stock, now);
        Assert.Equal(Run(Programs(), third).Settings!.Stock, now);
    }

    [Fact]
    public void One_that_is_only_saved_again_is_not_read_again()
    {
        string first = Put("OP1.nc", First);
        string second = Put("OP2.nc", After("OP1 UP BACK ZERO LEFT FRONT"));
        var programs = Programs();
        var stock = Run(programs, second).Settings!.Stock;
        File.SetLastWriteTimeUtc(first, File.GetLastWriteTimeUtc(first).AddMinutes(1));
        Assert.Same(stock, Run(programs, second).Settings!.Stock);
        Assert.Equal(1, _read);
    }

    /// <summary>What was read for one program counts for another: whether they go in a circle depends on who asks.</summary>
    [Fact]
    public void A_circle_is_seen_from_each_program_by_itself()
    {
        string first = Put("OP1.nc", First);
        string second = Put("OP2.nc", After("OP1 UP BACK ZERO LEFT FRONT"));
        string third = Put("OP3.nc", After("OP2 ZERO LEFT FRONT"));
        var programs = Programs();
        Run(programs, third);
        Put("OP1.nc", After("OP3 ZERO LEFT FRONT"));
        foreach (string file in new[] { first, second, third })
        {
            var error = Assert.Single(Run(programs, file).Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
            Assert.Contains($"{Path.GetFileName(file)} → ", error.Message);
        }
    }

    [Fact]
    public void One_that_comes_or_goes_is_seen()
    {
        string second = Put("OP2.nc", After("OP1 UP BACK ZERO LEFT FRONT"));
        var programs = Programs();
        Assert.True(Run(programs, second).Settings!.StockIsMissing);
        string first = Put("OP1.nc", First);
        Assert.False(Run(programs, second).Settings!.StockIsMissing);
        File.Delete(first);
        var path = Run(programs, second);
        Assert.Null(StockBox.Automatic(path));
        Assert.Contains(path.Diagnostics, d => d.Severity == DiagnosticSeverity.Error && d.Message.Contains("no program \"OP1\""));
    }

    [Fact]
    public void A_subprogram_of_an_earlier_one_counts_too()
    {
        Put("OP1.nc", First.Replace("G1 Z-10 F500\nX70", "M98 P2001"));
        Put("O2001.nc", "O2001\nG1 Z-10 F500\nX70\nM99\n");
        string second = Put("OP2.nc", After("OP1 UP BACK ZERO LEFT FRONT"));
        var programs = new EarlierPrograms((file, _) => new(new InterpreterOptions { SubprogramSource = n => Editing.ProgramFolder.Subprogram(file, n) }, ProgramReading.Own));
        var stock = Run(programs, second).Settings!.Stock;
        Assert.NotNull(stock);
        Put("O2001.nc", "O2001\nG1 Z-14 F500\nX70\nM99\n");
        Assert.NotEqual(stock, Run(programs, second).Settings!.Stock);
    }

    [Fact]
    public void Programs_that_name_each_other_are_an_error()
    {
        Put("OP1.nc", After("OP3 ZERO LEFT FRONT"));
        Put("OP2.nc", After("OP1 ZERO LEFT FRONT"));
        string third = Put("OP3.nc", After("OP2 ZERO LEFT FRONT"));
        var error = Assert.Single(Run(Programs(), third).Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Contains("OP3.nc → OP2.nc → OP1.nc → OP3.nc", error.Message);
        Assert.Equal(3, new PartPrograms().Of(third, File.ReadAllText(third)).Count);
    }

    [Fact]
    public void An_estimated_stock_stays_estimated_two_clampings_on()
    {
        Put("OP1.nc", First.Replace("(CUTSIGHT STOCK X0 Y0 Z-20 X60 Y40 Z0)\n", ""));
        Put("OP2.nc", After("OP1 UP BACK ZERO LEFT FRONT"));
        string third = Put("OP3.nc", After("OP2 ZERO LEFT FRONT"));
        Assert.Contains(Run(Programs(), third).Diagnostics, d => d.Severity == DiagnosticSeverity.Warning && d.Message.Contains("only estimated"));
    }

    [Fact]
    public void The_list_is_the_same_from_each_program()
    {
        Put("OP1.nc", First);
        Put("other.nc", First);
        Put("no stock.nc", "(CUTSIGHT T1 D10)\nG0 X0\nM30\n");
        Put("PART.stp", "(CUTSIGHT STOCK FROM OP1)");
        Put("OP1 holes.nc", After("OP1", "G0 X1"));
        Put("OP2.nc", After("OP1 UP BACK ZERO LEFT FRONT"));
        Put("OP3.nc", After("\"op2.NC\" UP BOTTOM TURN 90"));
        var list = new PartPrograms();
        (string, int)[] all = [("OP1.nc", 1), ("OP1 holes.nc", 1), ("OP2.nc", 2), ("OP3.nc", 3)];
        foreach (var (name, _) in all)
        {
            string file = Path.Combine(_folder, name);
            Assert.Equal(all, list.Of(file, File.ReadAllText(file)).Select(p => (p.Name, p.Clamping)));
        }
        Assert.Empty(list.Of(Path.Combine(_folder, "other.nc"), First));
        // What is in the editor counts, not the file.
        Assert.Equal(["OP1.nc", "OP1 holes.nc", "OP2.nc"], list.Of(Path.Combine(_folder, "OP2.nc"), After("OP1 UP LEFT")).Take(3).Select(p => p.Name));
        Assert.Equal(["OP2.nc", "OP3.nc"], list.Of(Path.Combine(_folder, "OP2.nc"), First).Select(p => p.Name));
        Assert.Equal(PartFace.Bottom, list.Of(Path.Combine(_folder, "OP1.nc"), First)[^1].Place!.Up);
    }

    [Fact]
    public void One_that_is_missing_stands_in_the_list()
    {
        string second = Put("OP2.nc", After("OP1 UP BACK ZERO LEFT FRONT"));
        var list = new PartPrograms().Of(second, File.ReadAllText(second));
        Assert.Equal([("OP1", 1, true), ("OP2.nc", 2, false)], list.Select(p => (p.Name, p.Clamping, p.IsMissing)));
        Assert.Empty(new PartPrograms().Of(null, First));
        Assert.Empty(new PartPrograms().Of("new 1", First));
    }

    [Fact]
    public void A_long_program_is_only_read_at_its_top()
    {
        Put("OP1.nc", First);
        string text = After("OP1 UP BACK ZERO LEFT FRONT") + string.Concat(Enumerable.Repeat("(şăţâî)\n", 20_000));
        Put("OP2.nc", text);
        Assert.Equal(2, new PartPrograms().Of(Path.Combine(_folder, "OP1.nc"), First).Count);
    }

    [Theory]
    [InlineData("OP1", "OP1.nc")]
    [InlineData("op1.TAP", "OP1.tap")]
    [InlineData("OP1.x", null)]
    [InlineData("OP2", null)]
    public void A_program_is_found_by_its_name(string name, string? found)
    {
        Put("OP1.nc", "");
        Put("OP1.tap", "");
        Put("OP1.x", "");
        string own = Put("OP2.nc", "");
        Assert.Equal(found, Path.GetFileName(Editing.ProgramFolder.Named(own, name)));
        Assert.Equal("OP1", Editing.ProgramFolder.NameFor(own, Path.Combine(_folder, "OP1.nc")));
        Assert.Equal("OP1.tap", Editing.ProgramFolder.NameFor(own, Path.Combine(_folder, "OP1.tap")));
    }

    [Theory]
    [InlineData("OP2.nc", "OP1")]
    [InlineData("op10.nc", "OP9")]
    [InlineData("OP1.nc", null)]
    [InlineData("1203-20.nc", "1203-10")]
    [InlineData("1204-20.nc", null)]
    [InlineData("O0002", "O0001")]
    [InlineData("plate.nc", null)]
    public void The_program_before_is_proposed_by_its_name(string name, string? before)
    {
        foreach (string file in new[] { "OP1.nc", "OP3.nc", "OP9.nc", "OP10.nc", "1203-10.nc", "1203-20.nc", "O0001.nc", "O0001.tap", "plate.nc", "OP1.stl" })
            Put(file, "");
        Assert.Equal(before, PartPrograms.Before(Path.Combine(_folder, name)));
    }
}
