using System.Text.RegularExpressions;
using CutSight.Core.Analysis;
using CutSight.Core.GCode;
using CutSight.Core.Machines;
using CutSight.Core.Machining;
using CutSight.Core.Toolpaths;
using CutSight.Core.Wire;

namespace CutSight.Core.Tests;

/// <summary>
/// Programs in tests/crashes that are safe as they stand, and below some of their lines the same line with a mistake that ends in
/// a crash. The safe program has to stay silent; with each of the mistakes the crash has to be told, on its line and as what it is.
/// How they are written: tests/crashes/README.md.
/// </summary>
public class CrashTests
{
    private static readonly string Folder = Path.Combine(ExpectedMovesTests.Root, "tests", "crashes");

    /// <summary>A line of a program with a mistake in it.</summary>
    /// <param name="Line">The line it replaces, zero-based, in the program without the mistakes.</param>
    /// <param name="At">Where the crash is told.</param>
    /// <param name="Kinds">What is told there.</param>
    private sealed record Mistake(int Line, string Text, int At, string[] Kinds);

    private static readonly Regex Written = new(@"^=>\s?(?<text>.*?)\s*!\s*(?<kinds>[a-z0-9?~^ ]*?)\s*(?<at>[+-]\d+)?$", RegexOptions.CultureInvariant);

    private static (List<string> Safe, List<Mistake> Mistakes) Read(string file)
    {
        var safe = new List<string>();
        var mistakes = new List<Mistake>();
        foreach (string line in File.ReadAllLines(file))
        {
            if (!line.TrimStart().StartsWith("=>", StringComparison.Ordinal))
            {
                safe.Add(line);
                continue;
            }
            var written = Written.Match(line.Trim());
            Assert.True(written.Success, $"{Path.GetFileName(file)}: {line}");
            int at = safe.Count - 1;
            mistakes.Add(new Mistake(at, written.Groups["text"].Value, at + (written.Groups["at"].Success ? int.Parse(written.Groups["at"].Value) : 0),
                written.Groups["kinds"].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries)));
        }
        return (safe, mistakes);
    }

    public static TheoryData<string> Programs() => [.. Directory.GetFiles(Folder, "*.nc").Select(f => Path.GetFileNameWithoutExtension(f)).Order()];

    [Theory]
    [MemberData(nameof(Programs))]
    public void A_crash_is_told_and_its_safe_twin_is_silent(string name)
    {
        var (safe, mistakes) = Read(Path.Combine(Folder, name + ".nc"));
        Assert.NotEmpty(mistakes);
        var wrong = new List<string>();
        var silent = Told([.. safe]);
        wrong.AddRange(silent.Select(t => $"  safe, but told on line {t.Line + 1}, {safe[t.Line]}: {t.Kind}"));
        foreach (var mistake in mistakes)
        {
            var lines = safe.ToArray();
            lines[mistake.Line] = mistake.Text;
            var told = Told(lines);
            // What comes after a crash starts from a place where the tool never gets to.
            int first = told.Count == 0 ? -1 : told.Min(t => t.Line);
            var there = told.Where(t => t.Line == first).Select(t => t.Kind).Distinct().Order(StringComparer.Ordinal).ToArray();
            if (mistake.Kinds.Length == 0 ? told.Count > 0 : first != mistake.At || !there.SequenceEqual(mistake.Kinds.Order(StringComparer.Ordinal)))
                wrong.Add($"  {safe[mistake.Line]} => {mistake.Text}\n    expected on line {mistake.At + 1}: {string.Join(' ', mistake.Kinds)}\n    told: {(first < 0 ? "nothing" : $"on line {first + 1}: {string.Join(' ', there)}")}");
        }
        Assert.True(wrong.Count == 0, $"{name}:\n{string.Join('\n', wrong)}");
    }

    /// <summary>All the crashes that are told for a program, worked out as the viewer does it, with a ? where only one way of a rapid leads to them, a ~ where it depends on a size that is assumed, and a ^ where a probe may stop before.</summary>
    private static List<(int Line, string Kind)> Told(string[] lines)
    {
        var path = Interpreter.Run(string.Join('\n', lines), new InterpreterOptions { Machines = MachineTemplates.All });
        Assert.Empty(path.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => $"line {d.Line + 1}: {d.Message}"));
        var stock = StockBox.Automatic(path)!;
        var fixture = path.Settings?.Fixture ?? SimpleFixture.None;
        var told = new List<(int, string)>();
        IReadOnlyList<Collision> collisions = [];
        var input = new CheckInput { FixtureChosen = !fixture.IsEmpty, SecondChuckGiven = fixture.SecondChuck is not null };
        if (path.IsTurning)
        {
            var run = TurnedSimulation.Run(path, stock);
            (collisions, input) = (run.Collisions, input with { Turned = run });
        }
        else
        {
            var run = MaterialSimulation.Run(path, stock, 300);
            (collisions, input) = ([.. run.Collisions, .. run.RapidCollisions], input with { Stock = run });
        }
        if (!fixture.IsEmpty || path.TableDisc is not null)
        {
            var hits = path.IsTurning ? LatheFixtureCheck.Run(path, fixture, stock).Hits : FixtureCheck.Run(path, fixture, stock).Hits;
            input = input with { FixtureHits = hits };
            told.AddRange(hits.Select(h => (h.Line, (h.Table ? "table" : path.IsWireEdm ? "wire" : h.Chuck || path.IsTurning && !h.Tailstock && !h.SecondChuck ? "chuck" : h.SecondChuck ? "chuck2" : h.Tailstock ? "tailstock" : "fixture") + (h.IfEachAxis ? "?" : "") + (h.Assumed ? "~" : "") + (h.IfProbeGoesOn ? "^" : ""))));
        }
        told.AddRange(collisions.Select(c => (c.Line, c.Kind.ToString().ToLowerInvariant() + (c.IfEachAxis ? "?" : "") + (c.Assumed ? "~" : ""))));
        if (input.Stock is { } cut)
            told.AddRange(CutCheck.Under(cut, false).Select(d => (d.Line, "below")).Concat(cut.TightShanks.Select(t => (t.Line, "tight"))));
        if (input.Turned is { } turned)
            told.AddRange(TurningCheck.ToolChanges(turned).Select(d => (d.Line, "change")));
        if (MachineCheck.Find(path) is { } fit)
            told.AddRange(fit.Messages.Where(d => d.Severity != DiagnosticSeverity.Info).Select(d => (d.Line, "machine")));
        if (path.IsWireEdm)
            told.AddRange(WireLean.Check(path).Where(d => d.Severity != DiagnosticSeverity.Info).Select(d => (d.Line, "lean")));
        // The list of checks says the same.
        bool bad = ProgramChecks.Find(path, input).Any(c => c.State is CheckState.Warning or CheckState.Error && c.Name.English is not ("Spindle turning (M03, S)" or "Tool length (G43, H)" or "Operations that cut nothing" or "Passes, offsets and start holes" or "Back edge of the insert against the contour"));
        Assert.Equal(told.Count > 0, bad);
        return told;
    }
}
