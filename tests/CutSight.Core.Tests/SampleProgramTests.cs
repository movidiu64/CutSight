using CutSight.Core.GCode;

namespace CutSight.Core.Tests;

/// <summary>Every program in samples/ must run without errors.</summary>
public class SampleProgramTests
{
    public static TheoryData<string> Samples()
    {
        var data = new TheoryData<string>();
        foreach (string path in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "samples"), "*.nc"))
            data.Add(Path.GetFileName(path));
        return data;
    }

    [Theory]
    [MemberData(nameof(Samples))]
    public void Sample_runs_without_errors(string fileName)
    {
        string text = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "samples", fileName));
        var toolpath = Interpreter.Run(text);

        Assert.NotEmpty(toolpath.Moves);
        var errors = toolpath.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors.Select(e => $"line {e.Line + 1}: {e.Message}")));
    }
}
