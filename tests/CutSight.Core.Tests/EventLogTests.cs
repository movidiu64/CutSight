using CutSight.Core.Diagnostics;

namespace CutSight.Core.Tests;

public sealed class EventLogTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"cutsight-log-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_folder))
            Directory.Delete(_folder, recursive: true);
    }

    private string Read(string name = EventLog.Name) => File.ReadAllText(Path.Combine(_folder, name));

    [Fact]
    public void It_never_grows_past_its_limit_and_keeps_the_newest()
    {
        const int limit = 20_000;
        using (var log = new EventLog(_folder, limit))
        {
            for (int i = 0; i < 3000; i++)
            {
                log.Write($"entry {i}");
                if (i % 50 == 0)
                    log.Flush();
            }
            log.Flush();
            log.Write(new string('x', 100_000));
            log.Write("the last one");
        }
        var files = new DirectoryInfo(_folder).GetFiles();
        Assert.True(files.Length <= 2);
        Assert.True(files.Sum(f => f.Length) <= limit, $"{files.Sum(f => f.Length)} bytes");
        Assert.Contains("the last one", Read());
    }

    [Fact]
    public void It_goes_on_with_the_file_of_the_run_before()
    {
        using (var log = new EventLog(_folder))
            log.Write("first run");
        using (var log = new EventLog(_folder))
            log.Write("second run");
        Assert.Matches("(?s)first run.*second run", Read());
    }

    [Fact]
    public void An_error_that_comes_back_is_counted_not_written_again()
    {
        using (var log = new EventLog(_folder))
        {
            for (int i = 0; i < 1234; i++)
                log.Error("while drawing", new InvalidOperationException("no picture"));
        }
        string[] lines = Read().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(5, lines.Count(l => l.Contains("no picture"))); // the first, the 10th, 100th, 1000th and all of them
        Assert.Contains("1234 times in all: Error while drawing: System.InvalidOperationException: no picture", lines[^1]);
    }

    [Fact]
    public void Names_of_files_and_text_of_programs_are_left_out()
    {
        using (var log = new EventLog(_folder))
            log.Error("while reading", new IOException("Could not find file 'C:\\Jobs\\Customer's part.nc'.", new FormatException("The input string \"X12.5\" was not in a correct format.")));
        string text = Read();
        Assert.Contains("Could not find file '…'.", text);
        Assert.Contains("caused by System.FormatException: The input string '…' was", text);
        Assert.DoesNotContain("Customer", text);
        Assert.DoesNotContain("part.nc", text);
        Assert.DoesNotContain("X12.5", text);
    }

    [Fact]
    public void Without_a_place_to_write_nothing_happens()
    {
        Directory.CreateDirectory(_folder);
        string file = Path.Combine(_folder, "file");
        File.WriteAllText(file, "");
        using var log = new EventLog(Path.Combine(file, "log"));
        for (int i = 0; i < 2000; i++)
            log.Write("nowhere");
        log.Flush();
    }
}

public sealed class PictureCostsTests
{
    [Fact]
    public void The_log_says_what_the_pictures_of_a_run_cost()
    {
        var costs = new PictureCosts();
        Assert.Equal("no pictures", costs.Describe(1));
        costs.Add(10, 4);
        costs.Add(150, 100);
        Assert.Equal("2 pictures, 4.0 in a second, 80.0 ms each (52.0 ms the graphics card), the longest 150 ms, 1 over 100 ms", costs.Describe(0.5));
        costs.Clear();
        Assert.Equal("no pictures", costs.Describe(1));
    }
}
